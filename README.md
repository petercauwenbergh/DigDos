# Digitaal Dossier

Interne ASP.NET Core-webapp voor Chrome op de Zebra TC27. Zoek op een barcode of intern artikelnummer, bekijk dossierbestanden en voeg met fotorecht een opname toe. Dezelfde .NET 10-app kan interactief draaien of als Windows-service.

## Lokaal starten

Installeer op Windows de [.NET SDK 10.0.404](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) en de VS Code-extensie **C#** (`ms-dotnettools.csharp`). Open deze werkmap. Vertrouw eenmalig het lokale ontwikkelcertificaat en druk in VS Code op F5 met **DigDoss · lokale demo**.

```powershell
dotnet dev-certs https --trust
dotnet watch --project src/DigDoss run --launch-profile Development
dotnet test
```

VS Code bouwt de debugprofielen naar afzonderlijke mappen onder `.build/debug`. Daardoor kan `dotnet build` naar `bin` blijven schrijven terwijl de app draait. Druk op **Shift+F5** en daarna op **F5** om de app opnieuw te bouwen en te starten onder de debugger.

De demo opent op [https://localhost:7164](https://localhost:7164). Meld aan met `foto` (lezen en uploaden) of `lezer` (lezen). Gebruik `admin` voor [configuratiebeheer](https://localhost:7164/admin). Alle drie gebruiken wachtwoord `lokaal`. Development luistert alleen op loopback en gebruikt een lokale SQLite-database en dossiers onder `src/DigDoss/.local`. Wijzigingen via `/admin` staan in `src/DigDoss/.local/appsettings.local.json`.

Zet in `/admin` onder **Odoo** de instelling **Odoo-catalogus gebruiken in Development** op **Ja** en pas de configuratie toe. De app laadt de gekozen bedrijven bij het opstarten en daarna dagelijks op het ingestelde tijdstip. Zoekopdrachten gebruiken eerst de lokale catalogus in het geheugen. Bij een zoekmisser vraagt de app Odoo gericht naar de referentie of barcode. Aanmelden en fotorechten gebruiken de lokale gebruikers.

### De demo testen op een scanner

1. Kies een DNS-naam onder een publiek beheerd domein. Voeg in de interne DNS een `A`-record toe dat die naam naar het wifi-IPv4-adres van de pc stuurt. Vraag voor dezelfde naam een Let's Encrypt-certificaat aan met DNS-01. De verificatie gebruikt een publiek `TXT`-record onder `_acme-challenge`, de webapp blijft op het lokale netwerk. Bewaar met win-acme het certificaat in `LocalMachine\My`, met de gekozen DNS-naam als certificaatonderwerp. Gebruik de DNS-providerplugin voor automatische verlenging. [Let's Encrypt DNS-01](https://letsencrypt.org/docs/challenge-types/#dns-01-challenge) · [Windows-certificaatopslag in win-acme](https://www.win-acme.com/reference/plugins/store/certificatestore)
2. Stel via `/admin` op `https://localhost:7164` een lokaal lees- of fotoaccount in met een eigen wachtwoord. Het standaard demowachtwoord werkt alleen op de pc zelf.
3. Stop de gewone demo als die draait. Open PowerShell als administrator en start de netwerktest vanuit de projectmap. Die start één app met de lokale beheerpagina op poort `7164` en de scannerpagina op poort `7166`. Het script bepaalt het subnet van de gekozen netwerkkaart en maakt tijdelijk een firewallregel voor dat subnet. Kestrel zoekt het certificaat bij iedere start op in de Windows-certificaatopslag.

   ```powershell
   .\Start-ScannerTest.ps1 -PcIp 192.168.1.10 -DnsName digdoss-test.example.com
   ```

4. Open op de scanner `https://<dns-naam>:7166` en meld aan. De netwerktest gebruikt de lokale dossiers en Odoo-instellingen van Development. Gebruik de demo op `https://localhost:7164` voor `/admin`.
5. Stop de netwerktest in PowerShell met **Ctrl+C**. De app stopt met luisteren op poort `7166` en het script verwijdert zijn tijdelijke firewallregel.

Heb je het certificaat als PFX, geef dan ook `-CertificatePath` mee. Het script vraagt het wachtwoord bij het starten.

| Invoer | Demogeval |
| --- | --- |
| `5412345678908` of `9015-01174` | Montagebeugel gegalvaniseerd |
| `0012-00003` | Artikelnummer met voorloopnullen |
| `5412345678922` of `123412345` | Eerste gerichte opzoeking voegt het artikel aan de cache toe |
| `DUBBEL` | Twee Odoo-varianten, kies het gewenste artikel |

In Development kun je ook een bestaand dossier in de ingestelde dossiermap opzoeken op artikelnummer. Nieuwe dossiermappen gebruiken het artikelnummer met streepje, zoals `35G/3500-00010`. De app kan ook bestaande mappen met negen cijfers openen.

Maak voor een leeg dossier bijvoorbeeld `src/DigDoss/.local/dossiers/00G/0012-00003` aan. Plaats een PDF of afbeelding in die map om de preview te oefenen. Een eerste foto voor `9015-01174` komt standaard onder `90G/9015-01174/901501174.png`. Kies op `/admin` onder **Dossier** bij **Bestandstype van opgeslagen foto's** tussen PNG en JPEG. Bij een geldig artikelnummer zonder lokaal dossier ziet de demogebruiker met fotorecht **Foto toevoegen**. De map wordt pas gemaakt bij het opslaan van een geldige foto.

Plaats in `src/DigDoss/.local` een leeg bestand met de volgende naam. Verwijder het bestand om de normale toestand te herstellen.

| Bestand | Effect |
| --- | --- |
| `odoo.offline` | Gerichte catalogusvragen en fotorechten falen. Een reeds gevulde cache blijft leesbaar. |
| `refresh.fail` | Volledige vernieuwing faalt terwijl de API bereikbaar blijft. Gebruik voor een directe test een geauthenticeerde POST naar `/api/demo/refresh` met de antiforgery-header, zoals in `tests/browser-smoke.cjs`. |
| `foto.revoke` | Het demo-fotorecht is meteen ingetrokken. Test dit ook nadat de opname al is gemaakt. |

## Windows-installatie

- [MSI en bouwscript](installer/Build-Msi.ps1). Bouw met `powershell -ExecutionPolicy Bypass -File installer/Build-Msi.ps1 -Version 1.1.0`. Het pakket staat in `artifacts/DigDoss-1.1.0-win-x64.msi`.
- [Installatie- en beheerhandleiding](docs/beheer.md). Hierin staan ook acceptatie, Odoo-rechten, testscanners, TLS, logging en upgrades.
- [Verificatie en acceptatie](docs/acceptatie.md).

Broncode staat in `src/DigDoss`, xUnit-tests in `tests/DigDoss.Tests` en WiX in `installer`. De app serveert Mozilla PDF.js 6.5.438 lokaal uit `wwwroot/pdfjs`. De afbeeldingdecoder is SkiaSharp. [PDF.js-release](https://github.com/mozilla/pdf.js/releases/tag/v6.5.438) · [SkiaSharp-pakket](https://www.nuget.org/packages/SkiaSharp/4.157.0).

## Keuzes bij de bouwprompt

- De MSI registreert de service met handmatige start. Na configuratie zet de beheerder de service op automatisch starten. De service- en Odoo-geheimen worden buiten de MSI ingesteld.
- Dossierinzage is standaard voor iedere individueel aangemelde gebruiker. Een optionele UPN-lijst beperkt inzage. Actueel fotorecht wordt via een Odoo-groep en voor bedrijfsgebonden producten via het Odoo-bedrijf gecontroleerd.
- Het ISO-weekoverzicht is een lokale CSV-export voor beheerders met toegang tot ProgramData. Weekmail gebruikt optioneel SMTP met STARTTLS.
- Een schrijfslot wordt lokaal per app-installatie afgedwongen. De beheerder wijst één schrijvende instantie aan voor de SMB-share.
- De aangeleverde MSI is ongetekend. Certificaatvertrouwen, het eigen distributiebeleid en de acceptatiechecks voor de doelomgeving staan in de beheerhandleiding.

## To-do

- [x] Vinkje 'Gebruiker en wachtwoord onthouden' op het aanmeldscherm. Laat de browser het wachtwoord beheren. Het oogje toont alleen handmatig getypte invoer.
- [x] Testknop in de Odoo-configuratie voor de ingevulde instellingen, met de verbindingsstatus en het tijdstip van de laatste test.
- [x] Wisknop zolang het zoekveld tekst bevat. De knop leegt het zoekveld en het voorbeeldvenster.
- [ ] Toon bij een leeg zoekveld een cameraknop op de plek van de wisknop. Gebruik de camera om een barcode te scannen en start de zoekopdracht met de gescande code.
