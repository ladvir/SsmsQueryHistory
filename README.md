# SSMS Query History

Rozšíření pro **SQL Server Management Studio 21 a novější** (21.6.17+, 22.x), které ukládá každý spuštěný dotaz
a umožňuje historii procházet přímo v SSMS.

U každého spuštění se uloží:

| Položka        | Popis                                                                          |
|----------------|--------------------------------------------------------------------------------|
| datum a čas    | lokální čas spuštění včetně časového posunu                                    |
| text dotazu    | označený text, nebo celý dokument, pokud nic označeného není (stejně jako SSMS) |
| server         | server aktivního okna dotazu                                                   |
| databáze       | aktuální databáze okna (z titulku okna, jinak databáze z připojení)            |
| login          | SQL login (u Windows autentizace prázdný) – lze vypnout                        |
| uživatel Windows | `DOMÉNA\jméno`, pod kterým běží SSMS – **ve výchozím stavu se neukládá**     |
| soubor         | název okna / souboru (výchozí), volitelně úplná cesta nebo nic                 |

## Použití

* **Tools → Historie dotazů** (také **View → Other Windows → Historie dotazů**, zkratka **Ctrl+Shift+Alt+H**).
* Okno se standardně ukotví vedle okna *Output* a jde přesunout kamkoliv.
* **Hledat** – všechna zadaná slova musí být v textu dotazu, serveru, databázi, loginu nebo názvu souboru.
  `Esc` vymaže filtr, šipka dolů přeskočí do seznamu.
* **Období** – dnes / 7 / 30 / 90 dní / rok / vše.
* Hledá se přímo v souborech historie, od nejnovějšího měsíce, a načte se nejvýš *Maximální počet zobrazených
  záznamů* (výchozí 5000) nejnovějších shod a nejvýš 50 mil. znaků textu. Shody se ořezávají průběžně už při čtení,
  takže ani obří měsíční soubor nespotřebuje víc než zhruba dvojnásobek limitu.
  Když je výsledků víc, stavový řádek to ukáže; starší záznamy najdete zpřesněním hledání nebo období.
* Kliknutím na hlavičku sloupce se řadí (sloupec *Spuštěno* řadí podle skutečného času).
* Dole se zobrazuje celý text vybraného dotazu.
* **Dvojklik / Enter** – otevře dotaz v novém okně dotazu.
* **Ctrl+C / Kopírovat** – zkopíruje text dotazu (u více vybraných řádků oddělené `GO`).
* **Del / Smazat vybrané** – trvale odstraní záznamy z historie (např. dotaz s heslem).
* **Otevřít složku** – otevře složku se soubory historie v Průzkumníku.

Nově spuštěné dotazy se do otevřeného okna přidávají automaticky.

## Nastavení

**Tools → Options → SQL Query History → Obecné**

| Volba                       | Výchozí                           |
|-----------------------------|-----------------------------------|
| Zaznamenávat spuštěné dotazy | zapnuto                          |
| Maximální délka ukládaného dotazu (znaků) | 1 000 000            |
| Maskovat hesla a tajné hodnoty | zapnuto                         |
| Ukládat login SQL Serveru   | zapnuto                           |
| Ukládat uživatele Windows   | vypnuto                           |
| Ukládat dokument            | FileName (None / FileName / FullPath) |
| Nezaznamenávat dotazy odpovídající výrazu | prázdné              |
| Při otevření vložit hlavičku s původem | zapnuto                 |
| Maximální počet zobrazených záznamů | 5000                       |
| Složka s historií           | prázdné = `%LOCALAPPDATA%\SsmsQueryHistory` |
| Uchovávat historii (dní)    | 365 (0 = navždy)                  |

Ve složce lze použít proměnné prostředí. Úklid starých záznamů probíhá při startu SSMS a maže celé měsíční soubory.

## Bezpečnost a citlivá data

Historie je **citlivá**: obsahuje text dotazů v čitelné podobě (mohou v něm být hesla, tokeny, osobní údaje,
názvy interních serverů) a k nim metadata. Rozšíření data nešifruje.

* **Maskování** (výchozí zapnuto) – před uložením nahradí `PASSWORD = '…'`, `SECRET = '…'`, `PASSWORD = 0x…`,
  `IDENTIFIED BY '…'` a `Password=` / `Pwd=` v connection stringu za `***`. Je to heuristika, nezachytí všechno.
* **Metadata** – login, uživatel Windows a dokument mají vlastní volby. Výchozí je login ano, uživatel Windows ne
  (historie je stejně ve složce daného uživatele) a z dokumentu jen název souboru, ne úplná cesta. Změna se týká
  nových záznamů; starší záznamy lze smazat v okně historie nebo odstraněním měsíčních souborů.
* **Vynechání** – dotaz s komentářem `-- nohistory` (nebo `/* nohistory */`) se neuloží nikdy. Další dotazy lze
  vyloučit regulárním výrazem v nastavení (např. `CREATE\s+LOGIN|sp_addlinkedsrvlogin|CREDENTIAL`).
* **Oprávnění** – novou složku historie rozšíření zakládá s přístupem jen pro aktuálního uživatele a SYSTEM
  (bez dědění). Existující složku nemění, ale pokud je na síťové cestě, v OneDrive nebo čitelná pro
  Everyone / Users / Authenticated Users, zobrazí v okně historie upozornění a zapíše ho do ActivityLogu.
  Doporučení: ponechat výchozí `%LOCALAPPDATA%\SsmsQueryHistory`, nepoužívat sdílené ani synchronizované složky.
* **Obsah historie není důvěryhodný sám o sobě.** Dotaz z historie se jen vloží do nového editoru, nikdy se
  nespouští automaticky. Nad text se vloží komentář s časem, serverem a databází původního spuštění (lze vypnout),
  aby bylo vidět, odkud dotaz pochází a proti čemu běžel. Pokud se historie čte z jiné než výchozí složky,
  okno na to upozorní – do takové složky může zapisovat i někdo jiný, dotaz proto před spuštěním zkontrolujte.
  Neplatné záznamy (bez id, času nebo textu) se při načítání zahazují.
* **Mazání není bezpečné přepsání.** Smazání záznamu proudově zapíše zbytek měsíčního souboru do dočasného
  souboru ve stejné složce a originál nahradí atomicky (`File.Replace`) – při chybě zůstane původní soubor celý. Soubor se tím přepíše, ale kopie mohou zůstat v zálohách,
  stínových kopiích, historii verzí OneDrive nebo ve volném místě disku/SSD. Pokud se do historie dostalo heslo,
  změňte heslo.

## Formát dat

Historie je per uživatel Windows v jednoduchých textových souborech, jeden soubor na měsíc:

```
%LOCALAPPDATA%\SsmsQueryHistory\history-2026-11.jsonl
```

Každý řádek je jeden JSON objekt (JSON Lines):

```json
{"id":"3f0c…","executedAt":"2026-11-30T10:42:17.123+01:00","server":"SQLPROD01","database":"Sales","document":"report.sql","query":"SELECT TOP (100) *\nFROM dbo.Orders"}
```

Řádek delší než 24 mil. znaků se při čtení do paměti nenačte a přeskočí (okno upozorní na neúplný výsledek);
při mazání záznamů se takový cizí řádek beze změny zkopíruje. Limity paměti (výsledek hledání, okno, fronta zápisu)
započítávají všechna pole záznamu, nejen text dotazu.

Soubory jde číst čímkoliv dalším (PowerShell, Python, `OPENROWSET`…). Zápis je chráněný pojmenovaným mutexem,
takže může současně běžet víc instancí SSMS.

## Sestavení

Požadavky: **Visual Studio 2022/2026** s workloadem *Visual Studio extension development*, nebo **JetBrains Rider**
s MSBuild z Visual Studia / Build Tools. VSSDK se stahuje jako NuGet balíček `Microsoft.VSSDK.BuildTools`.

```powershell
msbuild SsmsQueryHistory.sln /restore /p:Configuration=Release
```

Výstup: `src\SsmsQueryHistory\bin\Release\SsmsQueryHistory.vsix`.

## Instalace

SSMS 21+ neinstaluje rozšíření přes VSIXInstaller – rozšíření se rozbalí do složky `Extensions` v instalaci SSMS:

```powershell
.\tools\Install-SsmsQueryHistory.ps1            # najde všechny SSMS 21+ (vyžádá si práva správce)
.\tools\Install-SsmsQueryHistory.ps1 -SsmsPath "C:\Program Files\Microsoft SQL Server Management Studio 21\Release"
```

Skript před zásahem do SSMS ověří každou položku archivu (odmítne absolutní cesty, `..` a cíle mimo složku
rozšíření), zkontroluje identitu balíčku a vypíše jeho SHA-256. Otisk lze vynutit parametrem
`-ExpectedSha256 <hex>`. Rozbaluje se nejdřív do dočasné složky v `%ProgramData%`, která vzniká rovnou
s oprávněním jen pro Administrators a SYSTEM (ne do uživatelského `%TEMP%`, kam by mohl zasahovat neelevovaný
proces); VSIX se do ní předem zkopíruje a otisk i rozbalení se dělají z kopie. Na celé cestě se kontrolují reparse
pointy (junction, symlink) a v takovém případě se instalace zastaví. Původní instalace se nahradí až po úspěšné
validaci a při chybě kopírování se vrátí zpět. Instalujte jen VSIX, který jste sami sestavili nebo jehož otisk znáte.

Ručně: obsah `.vsix` (je to ZIP) rozbalte do
`C:\Program Files\Microsoft SQL Server Management Studio 22\Release\Common7\IDE\Extensions\SsmsQueryHistory`
(pro SSMS 21 analogicky `...Management Studio 21\Release\...`) a restartujte SSMS.

Odinstalace: `.\tools\Uninstall-SsmsQueryHistory.ps1` (historie zůstane zachovaná).

### Ladění

1. Sestavte s `/p:DeployToSsms=true` z Visual Studia spuštěného jako správce – soubory se po buildu zkopírují
   přímo do SSMS (`CopyVsixExtensionFiles`).
2. F5 spustí `Ssms.exe /log`. Chyby rozšíření se zapisují do ActivityLogu
   (`ActivityLog.xml` v profilové složce SSMS pod `%APPDATA%\Microsoft\`, zdroj `SsmsQueryHistory`).

Cestu k SSMS lze přepsat vlastností `SsmsInstallDir` (výchozí: SSMS 22, pokud existuje, jinak 21).

## Jak to funguje

* Balíček se načítá na pozadí hned po startu SSMS (`ProvideAutoLoad` – ShellInitialized / NoSolution).
* Přes DTE se zaregistruje na událost `BeforeExecute` příkazu **`Query.Execute`** (F5, Ctrl+E, tlačítko *Execute*).
* Informace o připojení se čtou z interní služby SSMS `ServiceCache.ScriptFactory.CurrentlyActiveWndConnectionInfo`
  **reflexí** – projekt tak nereferencuje žádné knihovny SSMS a nezávisí na jejich verzi.
* Na UI vlákně se při F5 jen přečte text a údaje o připojení (reflexe s cache). Dotaz delší než *Maximální délka
  ukládaného dotazu* se nečte ani neukládá (jen varování v ActivityLogu) – zkrácený text by nešlo spolehlivě
  zkontrolovat na `--nohistory`, vylučovací výraz ani zamaskovat. Maskování, filtrování a zápis běží na pozadí.
* Zápis obstarává jediný zapisovač na pozadí s omezenou frontou (500 záznamů / 20 mil. znaků), který zapisuje
  v dávkách pod jedním zámkem. Když je fronta plná (extrémně rychlé spouštění nebo nedostupný disk), nový záznam
  se zahodí a do ActivityLogu se zapíše varování s počtem zahozených – spuštění dotazu se nikdy nezdrží.
  Při zavření SSMS se fronta dopisuje nejvýš 3 sekundy.
* Zápis na disk probíhá mimo UI vlákno; jakákoliv chyba rozšíření se jen zaloguje a nikdy nezabrání spuštění dotazu.

## Omezení

* Microsoft rozšíření třetích stran v SSMS 21/22 oficiálně nepodporuje (nebrání ale jejich načtení).
  Po větší aktualizaci SSMS může být potřeba rozšíření upravit.
* Zachycuje se spuštění z editoru dotazů příkazem *Execute*. Dotazy, které SSMS spouští samo
  (Object Explorer, návrháře, „Select Top 1000 Rows“ apod.), se neukládají, pokud nejsou spuštěné z okna dotazu.
* Ukládá se text v okamžiku spuštění, ne výsledek, doba běhu ani případná chyba.
