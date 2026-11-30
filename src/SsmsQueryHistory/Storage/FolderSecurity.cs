using System;
using System.Collections.Generic;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace SsmsQueryHistory.Storage
{
    /// <summary>
    /// Oprávnění ke složce s historií. Historie obsahuje text dotazů v čitelné podobě,
    /// proto se nová složka zakládá jen pro aktuálního uživatele a u existující se hlásí, když je přístupná dalším.
    /// </summary>
    public static class FolderSecurity
    {
        private const FileSystemRights ReadRights = FileSystemRights.ReadData | FileSystemRights.ListDirectory;

        /// <summary>Vytvoří složku s oprávněním jen pro aktuálního uživatele a SYSTEM (bez dědění). Existující složku nemění.</summary>
        public static void EnsurePrivateFolder(string folder)
        {
            if (Directory.Exists(folder))
                return;

            var parent = Path.GetDirectoryName(folder);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            var inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

            var currentUser = WindowsIdentity.GetCurrent().User;
            if (currentUser != null)
            {
                security.SetOwner(currentUser);
                security.AddAccessRule(new FileSystemAccessRule(currentUser, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
            }
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));

            try
            {
                Directory.CreateDirectory(folder, security);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is PrivilegeNotHeldException || ex is InvalidOperationException)
            {
                // Např. síťová cesta, kde nejde nastavit vlastníka – založíme složku s výchozím oprávněním a nahlásíme to varováním.
                Log.Warning("Složku historie nešlo vytvořit s omezeným oprávněním (" + ex.Message + "), vytvářím ji s výchozím.");
                Directory.CreateDirectory(folder);
            }
        }

        /// <summary>
        /// Vrátí popis rizika, pokud je složka síťová, synchronizovaná (OneDrive) nebo čitelná pro širší skupiny uživatelů.
        /// Null = bez zjištěného rizika.
        /// </summary>
        public static string GetExposureWarning(string folder)
        {
            var warnings = new List<string>();

            if (folder.StartsWith(@"\\", StringComparison.Ordinal))
                warnings.Add("je na síťové cestě");

            foreach (var variable in new[] { "OneDrive", "OneDriveCommercial", "OneDriveConsumer" })
            {
                var oneDrive = Environment.GetEnvironmentVariable(variable);
                if (!string.IsNullOrEmpty(oneDrive) && folder.StartsWith(oneDrive.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add("se synchronizuje přes OneDrive");
                    break;
                }
            }

            try
            {
                if (Directory.Exists(folder) && IsReadableByBroadGroup(folder))
                    warnings.Add("je čitelná i pro další uživatele (Everyone / Users / Authenticated Users)");
            }
            catch (Exception ex)
            {
                Log.Warning("Nepodařilo se ověřit oprávnění složky historie: " + ex.Message);
            }

            return warnings.Count == 0 ? null : "Složka s historií " + string.Join(", ", warnings) + ".";
        }

        private static bool IsReadableByBroadGroup(string folder)
        {
            var broad = new[]
            {
                new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null)
            };

            var rules = Directory.GetAccessControl(folder).GetAccessRules(true, true, typeof(SecurityIdentifier));
            foreach (FileSystemAccessRule rule in rules)
            {
                if (rule.AccessControlType != AccessControlType.Allow || (rule.FileSystemRights & ReadRights) == 0)
                    continue;

                foreach (var sid in broad)
                {
                    if (sid.Equals(rule.IdentityReference))
                        return true;
                }
            }
            return false;
        }
    }
}
