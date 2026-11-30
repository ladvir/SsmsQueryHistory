using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Reflection;
using EnvDTE;
using EnvDTE80;
using Microsoft.VisualStudio.Shell;

namespace SsmsQueryHistory.Capture
{
    internal sealed class ConnectionDescriptor
    {
        public string Server { get; set; }
        public string Database { get; set; }
        public string Login { get; set; }
    }

    /// <summary>
    /// Přístup k interním službám SSMS (ServiceCache ze SqlPackageBase.dll).
    /// Řešeno reflexí, aby projekt nemusel referencovat knihovny SSMS a nezávisel na jejich verzi.
    /// Všechno je "best effort" – když se něco nepodaří, vrací se null a dotaz se uloží i tak.
    /// </summary>
    internal static class SsmsIntegration
    {
        private const string ServiceCacheTypeName = "Microsoft.SqlServer.Management.UI.VSIntegration.ServiceCache";
        private static Type _serviceCacheType;
        private static PropertyInfo _scriptFactoryProperty;

        // Reflexe se volá při každém F5 na UI vlákně – PropertyInfo se proto ukládají do cache.
        private static readonly Dictionary<(Type, string), PropertyInfo> PropertyCache = new Dictionary<(Type, string), PropertyInfo>();

        public static ConnectionDescriptor TryGetActiveConnection(DTE2 dte)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var result = new ConnectionDescriptor();
            try
            {
                var scriptFactory = GetScriptFactory();
                var wndConnectionInfo = GetProperty(scriptFactory, "CurrentlyActiveWndConnectionInfo");
                var uiConnectionInfo = GetProperty(wndConnectionInfo, "UIConnectionInfo");
                if (uiConnectionInfo != null)
                {
                    result.Server = GetProperty(uiConnectionInfo, "ServerName") as string;
                    result.Login = GetProperty(uiConnectionInfo, "UserName") as string;
                    var advanced = GetProperty(uiConnectionInfo, "AdvancedOptions") as NameValueCollection;
                    result.Database = advanced?["DATABASE"];
                }
            }
            catch (Exception ex)
            {
                Log.Warning("Nepodařilo se zjistit připojení aktivního okna: " + ex.Message);
            }

            // Databáze v UIConnectionInfo je ta, ke které se okno připojilo. Pokud ji uživatel změnil
            // (rozbalovací seznam / USE), aktuální název bývá v titulku okna: "Soubor.sql - SERVER.Databáze (login (spid))".
            var captionDatabase = TryGetDatabaseFromCaption(SafeCaption(dte), result.Server);
            if (!string.IsNullOrEmpty(captionDatabase))
                result.Database = captionDatabase;

            return result;
        }

        /// <summary>Otevře nové okno dotazu (s aktuálním připojením, pokud to SSMS umí) a vloží do něj text.</summary>
        public static bool TryOpenInNewQueryWindow(DTE2 dte, string text)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var opened = TryCreateBlankScriptViaServiceCache();
            if (!opened)
            {
                foreach (var command in new[] { "File.NewQuery", "Query.NewQueryWithCurrentConnection" })
                {
                    try
                    {
                        dte.ExecuteCommand(command);
                        opened = true;
                        break;
                    }
                    catch (Exception)
                    {
                        // Příkaz v této verzi SSMS neexistuje – zkusíme další.
                    }
                }
            }

            if (!opened)
                return false;

            try
            {
                var textDocument = dte.ActiveDocument?.Object("TextDocument") as TextDocument;
                if (textDocument == null)
                    return false;

                textDocument.EndPoint.CreateEditPoint().Insert(text);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warning("Nepodařilo se vložit text do nového okna: " + ex.Message);
                return false;
            }
        }

        internal static string TryGetDatabaseFromCaption(string caption, string server)
        {
            if (string.IsNullOrEmpty(caption) || string.IsNullOrEmpty(server))
                return null;

            var marker = " - " + server + ".";
            var start = caption.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (start < 0)
                return null;

            start += marker.Length;
            var end = caption.IndexOf(" (", start, StringComparison.Ordinal);
            if (end <= start)
                return null;

            return caption.Substring(start, end - start).Trim();
        }

        private static string SafeCaption(DTE2 dte)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                return dte.ActiveWindow?.Caption;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool TryCreateBlankScriptViaServiceCache()
        {
            try
            {
                var scriptFactory = GetScriptFactory();
                if (scriptFactory == null)
                    return false;

                var method = scriptFactory.GetType()
                    .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .FirstOrDefault(m => m.Name == "CreateNewBlankScript"
                                         && m.GetParameters().Length == 1
                                         && m.GetParameters()[0].ParameterType.IsEnum);
                if (method == null)
                    return false;

                var scriptTypeEnum = method.GetParameters()[0].ParameterType;
                var sql = Enum.Parse(scriptTypeEnum, "Sql");
                method.Invoke(scriptFactory, new[] { sql });
                return true;
            }
            catch (Exception ex)
            {
                Log.Warning("CreateNewBlankScript selhalo: " + ex.Message);
                return false;
            }
        }

        private static object GetScriptFactory()
        {
            if (_scriptFactoryProperty == null)
            {
                _scriptFactoryProperty = GetServiceCacheType()?
                    .GetProperty("ScriptFactory", BindingFlags.Public | BindingFlags.Static);
            }
            return _scriptFactoryProperty?.GetValue(null, null);
        }

        private static Type GetServiceCacheType()
        {
            if (_serviceCacheType != null)
                return _serviceCacheType;

            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type type;
                try
                {
                    type = assembly.GetType(ServiceCacheTypeName, false);
                }
                catch (Exception)
                {
                    continue;
                }

                if (type != null)
                {
                    _serviceCacheType = type;
                    break;
                }
            }

            return _serviceCacheType;
        }

        private static object GetProperty(object target, string name)
        {
            if (target == null)
                return null;

            var key = (target.GetType(), name);
            PropertyInfo property;
            lock (PropertyCache)
            {
                if (!PropertyCache.TryGetValue(key, out property))
                {
                    property = key.Item1.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                    PropertyCache[key] = property;
                }
            }
            return property?.GetValue(target, null);
        }
    }
}
