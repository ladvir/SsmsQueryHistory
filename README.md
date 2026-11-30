# SSMS Query History

Rozšíření pro **SQL Server Management Studio 21 a novější** (21.6.17+, 22.x), které ukládá každý spuštěný dotaz
a umožňuje historii procházet, hledat v ní a znovu otevírat přímo v SSMS.

> Microsoft rozšíření třetích stran v SSMS 21/22 oficiálně nepodporuje (nebrání ale jejich načtení).
> Po větší aktualizaci SSMS může být potřeba rozšíření upravit.

## Co se ukládá

U každého spuštění dotazu (F5, Ctrl+E, tlačítko *Execute*):

| Položka          | Popis                                                                              | Výchozí     |
|------------------|------------------------------------------------------------------------------------|-------------|
| datum a čas      | lokální čas spuštění včetně časového posunu                                        | vždy        |
| text dotazu      | označený text, jinak celý dokument (stejně jako SSMS); hesla se maskují            | vždy        |
| server           | server aktivního okna dotazu                                                       | vždy        |
| databáze         | aktuální databáze okna (z titulku okna, jinak databáze z připojení)                | vždy        |
| login            | SQL login (u Windows autentizace prázdný)                                          | ukládá se   |
| uživatel Windows | `DOMÉNA\jméno`, pod kterým běží SSMS                                               | **neukládá se** |
| dokument         | název okna / souboru, volitelně úplná cesta nebo nic                               | jen název   |

Neukládá se výsledek dotazu, doba běhu ani případná chyba.

Do historie se **neuloží**:

* dotaz s komentářem `-- nohistory` nebo `/* nohistory */`,
* dotaz odpovídající vylučovacímu výrazu z nastavení,
* dotaz delší než *Maximální délka ukládaného dotazu* (výchozí 1 000 000 znaků) – nečte se ani nezkracuje,
  protože zkrácený text by nešlo spolehlivě zkontrolovat na `--nohistory`, vylučovací výraz ani zamaskovat;
  do ActivityLogu se zapíše varování,
* záznam, který se nevejde do fronty zápisu (extrémně rychlé spouštění nebo nedostupný disk) – s varováním.

## Použití

Okno otevřete přes **Tools → Historie dotazů**, **View → Other Windows → Historie dotazů** nebo zkratkou
**Ctrl+Shift+Alt+H**. Standardně se ukotví vedle okna *Output* a jde přesunout kamkoliv.

| Ovládání | Funkce |
|---|---|
| **Hledat** | všechna zadaná slova musí být v textu dotazu, serveru, databázi, loginu, dokumentu nebo čase spuštění; `Esc` vymaže, šipka dolů přeskočí do seznamu |
| **Období** | dnes / 7 / 30 (výchozí) / 90 dní / rok / vše |
| **Obnovit** | znovu načte historii ze souborů |
| hlavička sloupce | řazení (*Spuštěno* řadí podle skutečného času) |
| **Dvojklik / Enter / Otevřít v novém okně** | vloží dotaz do nového okna dotazu (nikdy ho nespouští) |
| **Ctrl+C / Kopírovat** | zkopíruje text dotazu; více vybraných oddělí `GO` |
| **Del / Smazat vybrané** | po potvrzení trvale odstraní záznamy z historie |
| **Otevřít složku** | otevře složku se soubory historie v Průzkumníku |

* Sloupce: *Spuštěno*, *Server*, *Databáze*, *Login*, *Soubor*, *Dotaz* (jednořádkový náhled).
* Pod seznamem je celý text vybraného dotazu s hlavičkou (čas, server, databáze, login, dokument).
  U velmi dlouhého dotazu se zobrazí prvních 200 000 znaků, celý text dostanete přes *Otevřít* nebo *Kopírovat*.
* Při otevření se nad dotaz vloží komentář s časem, serverem a databází původního spuštění (lze vypnout),
  ať je vidět, odkud dotaz pochází a proti čemu běžel.
* Nově spuštěné dotazy se do otevřeného okna přidávají automaticky, i když zrovna probíhá načítání.
* Hledá se přímo v souborech historie od nejnovějšího měsíce. Načte se nejvýš *Maximální počet zobrazených
  záznamů* (výchozí 5000) nejnovějších shod a nejvýš 50 milionů znaků (včetně metadat). Je-li shod víc,
  stavový řádek to ukáže; starší záznamy najdete zpřesněním hledání nebo období.
* Pokud některý soubor nejde přečíst nebo obsahuje poškozené či příliš dlouhé řádky, stavový řádek upozorní,
  že výsledek nemusí být úplný, a podrobnosti zapíše do ActivityLogu.
* Pokud je složka s historií sdílená, synchronizovaná, čitelná pro ostatní nebo jiná než výchozí, zobrazí se
  nad seznamem upozornění.

## Nastavení

**Tools → Options → SQL Query History → Obecné**

| Skupina | Volba | Výchozí |
|---|---|---|
| Záznam | Zaznamenávat spuštěné dotazy | zapnuto |
| Záznam | Maximální délka ukládaného dotazu (znaků) | 1 000 000 (10 000 – 10 000 000); delší se neukládají |
| Citlivá data | Maskovat hesla a tajné hodnoty | zapnuto |
| Citlivá data | Ukládat login SQL Serveru | zapnuto |
| Citlivá data | Ukládat uživatele Windows | vypnuto |
| Citlivá data | Ukládat dokument | `FileName` (`None` / `FileName` / `FullPath`) |
| Citlivá data | Nezaznamenávat dotazy odpovídající výrazu | prázdné (regulární výraz .NET, bez rozlišení velikosti písmen) |
| Okno historie | Při otevření vložit hlavičku s původem | zapnuto |
| Okno historie | Maximální počet zobrazených záznamů | 5000 (100 – 100 000) |
| Úložiště | Složka s historií | prázdné = `%LOCALAPPDATA%\SsmsQueryHistory` |
| Úložiště | Uchovávat historii (dní) | 365 (0 = navždy) |

* Ve složce lze použít proměnné prostředí (`%USERPROFILE%\…`).
* Změny metadat a maskování platí pro nové záznamy; starší lze smazat v okně historie nebo odstraněním souborů.
* Úklid starých záznamů probíhá při startu SSMS a maže celé měsíční soubory – záznam tak může zůstat až do konce
  měsíce, ve kterém překročí nastavenou lhůtu.

## Bezpečnost a citlivá data

Historie je **citlivá**: obsahuje text dotazů v čitelné podobě (hesla, tokeny, osobní údaje, názvy interních
serverů…) a k nim metadata. Rozšíření data **nešifruje**.

* **Maskování** – před uložením se za `***` nahradí `PASSWORD = '…'`, `OLD_PASSWORD = '…'`, `SECRET = '…'`,
  `PWD = '…'`, `PASSWORD = 0x…`, `IDENTIFIED BY '…'` a `Password=` / `Pwd=` v connection stringu.
  Text v editoru se nemění. Je to heuristika – nezachytí všechno; pokud maskování nejde dokončit, dotaz se neuloží.
* **Vynechání** – `-- nohistory` v dotazu, nebo vlastní výraz v nastavení, např.
  `CREATE\s+LOGIN|sp_addlinkedsrvlogin|CREDENTIAL`.
* **Metadata** – login, uživatel Windows a dokument mají vlastní volby (viz výše). Ve výchozím stavu se neukládá
  uživatel Windows (historie je stejně v jeho složce) ani úplná cesta k souboru.
* **Oprávnění** – novou složku historie rozšíření zakládá s přístupem jen pro aktuálního uživatele a SYSTEM
  (bez dědění). Existující složku nemění. Doporučení: ponechat výchozí `%LOCALAPPDATA%\SsmsQueryHistory`
  a nepoužívat sdílené ani synchronizované složky (OneDrive apod.).
* **Obsah historie není důvěryhodný sám o sobě.** Do jiné než výchozí složky může zapisovat i někdo jiný.
  Dotaz se z historie jen vkládá do editoru, nikdy nespouští – před spuštěním zkontrolujte text i připojení.
  Neplatné, poškozené a příliš dlouhé řádky (nad 24 milionů znaků) se při čtení přeskočí a nahlásí.
* **Mazání není bezpečné přepsání.** Smazání záznamu přepíše měsíční soubor (atomicky, viz níže), ale kopie
  mohou zůstat v zálohách, stínových kopiích, historii verzí OneDrive nebo ve volném místě disku/SSD.
  Pokud se do historie dostalo heslo, změňte ho.

## Formát dat

Historie je v textových souborech, jeden soubor na měsíc:

```
%LOCALAPPDATA%\SsmsQueryHistory\history-2026-11.jsonl
```

Každý řádek je jeden JSON objekt (JSON Lines, UTF-8 bez BOM):

```json
{"id":"3f0c…","executedAt":"2026-11-30T10:42:17.123+01:00","server":"SQLPROD01","database":"Sales","login":"app_reader","document":"report.sql","query":"SELECT TOP (100) *\nFROM dbo.Orders"}
```

Pole `login`, `windowsUser` a `document` chybí, pokud se podle nastavení neukládají. Starší záznamy mohou mít
`"truncated":true` (zkrácené ukládání z dřívější verze).

Soubory lze číst čímkoliv dalším (PowerShell, Python, `OPENROWSET`…). Více instancí SSMS může běžet současně:

* zápis i mazání jsou chráněné pojmenovaným mutexem (per složka),
* mazání zapisuje zbytek souboru proudově do dočasného souboru ve stejné složce a originál nahradí atomicky
  (`File.Replace`) – při chybě zůstane původní soubor celý; cizí příliš dlouhé řádky se zkopírují beze změny,
* pokud soubor zmizí mezi výpisem složky a čtením (retence, mazání jinou instancí), hledání se zopakuje.

## Sestavení

Požadavky: **Visual Studio 2022/2026** s workloadem *Visual Studio extension development*, nebo **JetBrains Rider**
s MSBuild z Visual Studia / Build Tools. Projekt cílí na .NET Framework 4.8 a Visual Studio SDK 17.0;
VSSDK se stahuje jako NuGet balíček `Microsoft.VSSDK.BuildTools`.

```powershell
msbuild SsmsQueryHistory.sln /restore /p:Configuration=Release
```

Výstup: `src\SsmsQueryHistory\bin\Release\SsmsQueryHistory.vsix`.

## Instalace

SSMS 21+ neinstaluje rozšíření přes VSIXInstaller – rozšíření se rozbalí do složky `Extensions` v instalaci SSMS.
Před instalací zavřete SSMS.

```powershell
.\tools\Install-SsmsQueryHistory.ps1                       # všechny nalezené SSMS 21+, vyžádá si práva správce
.\tools\Install-SsmsQueryHistory.ps1 -Configuration Debug  # VSIX z bin\Debug
.\tools\Install-SsmsQueryHistory.ps1 -SsmsPath "C:\Program Files\Microsoft SQL Server Management Studio 21\Release"
.\tools\Install-SsmsQueryHistory.ps1 -VsixPath .\SsmsQueryHistory.vsix -ExpectedSha256 <hex>
```

Instalátor běží se zvýšenými právy, proto:

* VSIX zkopíruje do dočasné složky v `%ProgramData%`, která vzniká rovnou s oprávněním jen pro Administrators
  a SYSTEM (ne do uživatelského `%TEMP%`); otisk SHA-256 i rozbalení dělá z této kopie,
* každou položku archivu ověří (odmítne absolutní cesty, `..`, `:` a cíle mimo složku rozšíření),
* na celé cestě kontroluje reparse pointy (junction, symlink) a v takovém případě se zastaví,
* zkontroluje identitu balíčku (Identity Id v manifestu, přítomnost DLL a pkgdef) a vypíše SHA-256;
  parametrem `-ExpectedSha256` lze otisk vynutit,
* původní instalaci nahradí až po úspěšné validaci, při chybě ji vrátí zpět.

Instalujte jen VSIX, který jste sami sestavili nebo jehož otisk znáte.

Ručně: obsah `.vsix` (je to ZIP) rozbalte do
`C:\Program Files\Microsoft SQL Server Management Studio 22\Release\Common7\IDE\Extensions\SsmsQueryHistory`
(pro SSMS 21 analogicky `...Management Studio 21\Release\...`) a restartujte SSMS.

Odinstalace: `.\tools\Uninstall-SsmsQueryHistory.ps1` (případně `-SsmsPath …`). Historie zůstane zachovaná.

### Ladění

1. Sestavte s `/p:DeployToSsms=true` z Visual Studia spuštěného jako správce – soubory se po buildu zkopírují
   přímo do SSMS (`CopyVsixExtensionFiles`).
2. F5 spustí `Ssms.exe /log`. Chyby a varování rozšíření jdou do ActivityLogu
   (`ActivityLog.xml` v profilové složce SSMS pod `%APPDATA%\Microsoft\`, zdroj `SsmsQueryHistory`).

Cestu k SSMS lze přepsat vlastností `SsmsInstallDir` (výchozí: SSMS 22, pokud existuje, jinak 21).

## Jak to funguje

* Balíček se načítá na pozadí hned po startu SSMS (`ProvideAutoLoad` – ShellInitialized / NoSolution).
* Přes DTE se zaregistruje na událost `BeforeExecute` příkazu **`Query.Execute`**.
* Informace o připojení se čtou z interní služby SSMS `ServiceCache.ScriptFactory.CurrentlyActiveWndConnectionInfo`
  **reflexí** (s cache) – projekt nereferencuje žádné knihovny SSMS a nezávisí na jejich verzi.
* Na UI vlákně se při F5 jen zjistí délka a přečte text a údaje o připojení. Vynechání, maskování a zápis běží
  na pozadí v jediném zapisovači s omezenou frontou (500 záznamů / 20 milionů znaků), který zapisuje v dávkách
  pod jedním zámkem. Při zavření SSMS se fronta dopisuje nejvýš 3 sekundy.
* Jakákoliv chyba rozšíření se jen zaloguje a nikdy nezabrání spuštění dotazu.
* Okno historie hledá v souborech na pozadí (předchozí hledání se zruší), průběžně drží jen nejnovější shody
  do limitu a záznamy přijaté během načítání sloučí s výsledkem (bez duplicit a bez právě smazaných záznamů).

### Struktura projektu

```
src/SsmsQueryHistory/
  SsmsQueryHistoryPackage.cs     balíček: inicializace, nastavení, zapisovač
  SsmsQueryHistoryPackage.vsct   menu a klávesová zkratka
  Capture/                       zachycení Query.Execute, přístup k SSMS (reflexe), maskování a vynechání
  Storage/                       soubory JSONL, hledání, zápisová fronta, čtení řádků s limitem, oprávnění složky
  UI/                            okno historie (WPF v kódu, barvy z motivu SSMS)
  Options/                       stránka Tools → Options
  Commands/                      příkaz pro otevření okna
tools/                           instalační a odinstalační skript
```

## Omezení

* Zachycuje se jen spuštění z editoru dotazů příkazem *Execute*. Dotazy, které SSMS spouští samo
  (Object Explorer, návrháře, „Select Top 1000 Rows“ apod.), se neukládají, pokud nejsou spuštěné z okna dotazu.
* Ukládá se text v okamžiku spuštění, ne výsledek, doba běhu ani případná chyba.
* Maskování hesel je heuristika; data se nešifrují.
* Retence maže celé měsíční soubory.
