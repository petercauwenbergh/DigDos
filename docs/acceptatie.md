# Verificatie en acceptatie

## Uitgevoerd in de Windows-werkmap

| Controle | Resultaat |
| --- | --- |
| .NET 10 xUnit | 27 geslaagd. Dekking omvat referentieformaten en voorloopnullen, het voorbeeldpad, ontbrekende en lege dossiers, Odoo RPC-domeinen en paginering, cachehits, samengevoegde misses, dubbele matches en gelukte en mislukte refresh. |
| Fotopublicatie en herstel | JPEG en PNG worden echte PNG. Tests controleren EXIF-rotatie, limieten, archivering, bestaande archiefnamen, gelijktijdige verzoeken, herhaalde upload-ID's en geweigerde of ingetrokken rechten. Hersteltests zetten het SQLite-journaal en de lokale bestanden in de toestanden direct na archiveren, na publiceren en tijdens een conflict. |
| Browser | Chrome op Windows met mobiele viewport en gesimuleerde toetsenbordinvoer. Getest met de administratief uitgepakte app via HTTPS. Login, Enter en knop, cache-miss, cameraformulier met een gekozen PNG, lokale preview, opnieuw nemen, annuleren, geweigerde upload en herpoging, geselecteerde nieuwe foto, PDF-voorbeeld en navigatie, bijlage, gebruikers zonder fotorecht, lokale junctions en hardlinks, de drie statuskleuren en herstel na een gesimuleerde webservertime-out. |
| VS Code | De startconfiguratie **DigDoss · lokale demo** startte de bouwtaak en stopte op een serverbreakpoint in `Program.cs`. |
| MSI | Self-contained x64 gebouwd met WiX 5.0.2. Windows Installer-validatie en administratieve extractie (`msiexec /a`) slaagden. De MSI-tabellen bevatten de service met handmatige start en de ACL voor ProgramData. WiX meldt bij bouwen dat neutrale taalmetadata is opgegeven voor SQLite en vier meegeleverde browserfonts. |
| Rapportage | Tests controleren Belgische ISO-weekgrenzen bij jaar- en zomertijdwisseling, CSV-escaping en de uitgeschakelde standaardinstelling voor mail. |

De browser gebruikte het lokale ontwikkelcertificaat met uitgeschakelde certificaatcontrole in de testcontext. Voor productie en de fysieke scanner moet Chrome de interne certificaatketen vertrouwen.

## Nog te controleren in de doelomgeving

- **Zebra TC27** — scan met het echte DataWedge-profiel. Test Enter, focus, achtercamera, opnieuw nemen, annuleren, bevestigen, meerbladige PDF en alle statuskleuren op de Android- en Chrome-versies uit het scannervlootbeheer.
- **Test-Odoo en Active Directory** — valideer LDAPS en individuele login. Controleer bedrijfsscope, echte productreferenties, mapping van UPN naar Odoo-gebruiker en groepsrechten. Trek het recht in midden in een opname. Simuleer Odoo-uitval met bruikbare cache en bij een lege cache na herstart.
- **SMB-acceptatieshare** — test het exacte pad, het dossierbestand, de rechten van het echte serviceaccount en de geautoriseerde PNG-vervanging. Onderbreek de service tussen archiveren en publiceren en herstart. Controleer behoud van oude en conflicterende bestanden en overeenstemming met de audit. Test ook share-uitval en de interpretatie van symlinks, junctions en hardlinks door de SMB-server.
- **Schone Windows-server of VM** — installeer, configureer en start de service onder het domeinserviceaccount. Herstart Windows en controleer automatisch opstarten. Installeer een hogere MSI-versie met bestaande ProgramData. Controleer service-identiteit, opstartmodus en ACL's na de upgrade en controleer behoud van ProgramData bij uninstall.
- **SMTP, indien ingeschakeld** — controleer STARTTLS, ontvanger, overzicht en herpoging met de lokale relay. Signaleer een mogelijke dubbele levering bij een herstart juist na SMTP-acceptatie.

## Browsertest herhalen

Start een verse administratief uitgepakte demo met `ASPNETCORE_ENVIRONMENT=Development` en `ASPNETCORE_URLS=https://localhost:7164`. Stel `DIGDOSS_SMOKE_HOME` in op de geïsoleerde map met de gestarte `DigDoss.exe`. De test simuleert daar een ontbrekende share en gebruikt tijdelijke demodossiers. Gebruik voor deze test een aparte kopie.

```powershell
npm install --prefix .build/browser --no-audit --no-fund playwright-core@1.61.1
$env:DIGDOSS_PLAYWRIGHT = Join-Path $PWD '.build/browser/node_modules/playwright-core'
$env:DIGDOSS_SMOKE_HOME = 'C:\Pad\Naar\Uitgepakte\Demo'
node tests/browser-smoke.cjs
```

De test gebruikt geïnstalleerde Chrome. Stel eventueel `DIGDOSS_CHROME` in op het volledige pad naar `chrome.exe`.
