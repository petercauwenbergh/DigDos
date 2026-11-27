# Installatie en beheer

## Installeren op Windows x64

1. Installeer het MSI-pakket vanuit een verhoogde PowerShell-sessie. Het pakket installeert onder `Program Files\DigDoss` en registreert de service `DigDoss` met handmatige start.
2. Kopieer het configuratievoorbeeld naar ProgramData. Controleer dat alleen Administrators en SYSTEM schrijfrecht hebben op de configuratie. Maak de afzonderlijke, schrijfbare servicemap `state` aan.
3. Kies in `services.msc` het domeinserviceaccount volgens het eigen beheerbeleid. Geef dat account **Log on as a service**. Voor een gMSA configureer je het account volgens het domeinbeleid. Het technische Odoo-account krijgt afzonderlijke API-rechten.
4. Geef het serviceaccount lees- en uitvoerrecht op `%ProgramData%\DigDoss` en wijzigingsrecht op de submap `state`. Beperk de share- en NTFS-rechten tot wat het account nodig heeft. Voor de fotoservice zijn lezen, mappen aanmaken, bestand aanmaken, verwijderen en hernoemen nodig. Beperk schrijfrechten op de dossierstructuur tot vertrouwde identiteiten. Plan één schrijvende DigDoss-service per share.
5. Vul het bestand in en zet `Dossier:Configured` op `true`. De Odoo-sleutel staat onder de ingestelde configuratiesleutel, bijvoorbeeld `Secrets:OdooKey` in het beveiligde configuratiebestand, of wordt door de beheerde secretprovider onder die configuratiesleutel geleverd. Geef het serviceaccount leesrecht. Stel een eventuele SMTP-sleutel op dezelfde wijze in. Gebruik voor een gewoon serviceaccount de servicebeheerinterface om referenties in te voeren.
6. Installeer een door de scanners vertrouwd HTTPS-servercertificaat in `LocalMachine\My`. Gebruik de DNS-naam in de SAN en in `AllowedHosts`. Geef het serviceaccount toegang tot de private sleutel. Maak een intern DNS-record en beperk TCP-poort 8443 of de gekozen poort in de firewall tot het scannernetwerk en beheer. TLS eindigt standaard rechtstreeks op Kestrel.
7. Voer de beheercheck uit onder de effectieve service-identiteit. Start daarna de service en controleer de HTTPS-aanmelding. Zet de opstartmodus op automatisch zodra de configuratie gevalideerd is.

```powershell
msiexec.exe /i .\DigDoss-1.1.0-win-x64.msi
$program = Join-Path $env:ProgramFiles 'DigDoss'
$data = Join-Path $env:ProgramData 'DigDoss'
Copy-Item (Join-Path $program 'appsettings.local.example.json') (Join-Path $data 'appsettings.local.json')
New-Item -ItemType Directory -Path (Join-Path $data 'state')

# Vervang het voorbeeldaccount door het effectieve serviceaccount.
icacls $data /grant 'BEDRIJF\svc-digdoss:(OI)(CI)(RX)'
icacls (Join-Path $data 'state') /grant 'BEDRIJF\svc-digdoss:(OI)(CI)(M)'

# Start deze check vanuit de effectieve service-identiteit.
& (Join-Path $program 'DigDoss.exe') --check

# Start en configureer de service als beheerder.
if (![Diagnostics.EventLog]::SourceExists('DigDoss')) {
    New-EventLog -LogName Application -Source DigDoss
}
Start-Service DigDoss
Get-Service DigDoss
Set-Service DigDoss -StartupType Automatic
```

De beheercheck controleert de configuratie, leesbaarheid van de share en de Odoo-catalogus onder de uitvoerende identiteit. Controleer LDAPS, het HTTPS-certificaat en schrijfrechten vervolgens met de effectieve service en een geautoriseerde testupload op de acceptatieshare.

Logs staan in `%ProgramData%\DigDoss\state\logs`; de Windows-service schrijft ook naar het Windows Application Event Log. De SQLite-audit en het hersteljournaal staan in `state\audit.db`. DPAPI beschermt de sessiesleutels in `state\keys` en de map-ACL beperkt toegang. Neem de database op in het back-upbeleid, inclusief WAL via een SQLite-consistente back-up of bij gestopte service. Gebruik lokale NTFS-opslag voor ProgramData.

## Configuratiebeheer in de browser

Open `/admin` met een toegestaan AD-account of lokaal beheeraccount. Voor het eerste beheeraccount in productie voeg je in `%ProgramData%\DigDoss\appsettings.local.json` bij `Administration:Users` de volledige UPN van een AD-beheerder toe. Development maakt bij het eerste gebruik de demoaccounts aan, waaronder `admin` met wachtwoord `lokaal`.

De beheerpagina toont afzonderlijke invulvelden en een serverpadkiezer. Bij **Dossier** stel je het uitvoerformaat van nieuwe foto's in op PNG of JPEG. Een formaatwijziging laat bestaande foto's staan. Bij het vervangen van een foto wordt de vorige foto met dezelfde extensie gearchiveerd. Met **Toepassen** bewaart de app de instellingen en start ze automatisch opnieuw. Bij een gewijzigde HTTPS-URL open je na het toepassen het nieuwe adres. Kan de app niet starten, dan probeert ze de vorige configuratie terug te zetten. Omgevingsoverrides houden hun voorrang. De locatiemappen voor de configuratie en appgegevens en de eerste activering blijven serverinstellingen. In Development zijn de koppelingen gesimuleerd en blijft de dossiermap onder `.local`. De Odoo-velden zijn bewerkbaar. De editor bewaart de waarden onder `.local/appsettings.local.json`.

Nieuwe sleutels en verbindingswachtwoorden worden in het gekozen configuratiebestand opgeslagen. Houd de bestandsrechten beperkt tot de service en serverbeheerders. Laat een geheim veld leeg om de bestaande waarde te behouden.

### Gebruikers

Een beheerder kan lokale gebruikers toevoegen, een rol kiezen, een account uitschakelen en een nieuw wachtwoord instellen. Een reset of rolwijziging maakt de bestaande sessie van de gebruiker ongeldig. Lokale wachtwoorden worden gehasht opgeslagen in `state\users.db` en worden nooit getoond. Neem `users.db` mee in de serviceback-up.

Lokale productieaccounts melden zich aan als `local:gebruikersnaam`. De lokale rol **Fotogebruiker** controleert in productie ook het Odoo-fotorecht. Koppel daarvoor `gebruikersnaam@local.digdoss` aan de juiste Odoo-gebruiker. Wachtwoorden voor AD-accounts worden in Active Directory ingesteld of gereset.

In productie bewerkt de pagina standaard `%ProgramData%\DigDoss\appsettings.local.json`. In productie is de map met het basisbestand standaard alleen-lezen voor de service. Stel bij `Administration:EditableFile` bijvoorbeeld `config/appsettings.local.json` in om de bewerkbare instellingen in een aparte map te bewaren. Maak deze map onder `%ProgramData%\DigDoss` en geef het serviceaccount wijzigingsrecht op die map. Plaats daarin een JSON-bestand met de bewerkbare waarden onder `Dossier`. Verplaats bewerkbare lijsten en mappings, zoals `CompanyIds`, `Users` en `ReadUsers`, naar dat bestand zodat ze één bron hebben. Houd de overige configuratie in het basisbestand.

## Taal per gebruiker

Via **Taal wijzigen** in de bovenbalk kiest elke aangemelde gebruiker Nederlands, Frans of Engels. Deze voorkeur wordt opgeslagen in `preferences.db` in de map voor appgegevens. Neem dit bestand mee in de back-up.

## Odoo 18 en Active Directory

- De app haalt de productcatalogus op bij opstarten en dagelijks op het ingestelde tijdstip. Bij een mislukte eerste laadpoging probeert de app het opnieuw. Een zoekopdracht die de cache mist zoekt rechtstreeks in Odoo. De catalogus bevat ook namen in actieve Odoo-talen voor Nederlands, Frans en Engels. De technische gebruiker heeft daarvoor leesrechten op `res.lang` nodig. Als de gewenste vertaling niet beschikbaar is, wordt de standaardnaam van Odoo gebruikt.
- De technische Odoo-gebruiker gebruikt een API-sleutel over HTTPS en moet leesrecht hebben op `product.product` binnen de ingestelde bedrijven. Controleer dat externe API-toegang op jullie Odoo-omgeving is ingeschakeld. De opvraging sorteert op oplopend ID, gebruikt pagina's van 500 varianten en bewaart ID, interne referentie, barcode, naam en bedrijf. Standaard gebruikt de app actieve records. `IncludeShared` stuurt bedrijfsoverstijgende records. `IncludeArchived` kan ook gearchiveerde producten in de catalogus opnemen.
- Stel `PhotoGroupId` in op het ID van de specifieke fotogroep. Koppel de door AD geverifieerde UPN via `Odoo:Users` aan het vaste interne ID van de Odoo-gebruiker. Bijvoorbeeld `scanner@bedrijf.example` naar `456`. Zorg dat het technische account met beperkte ACL en recordregels alleen de gemapte gebruikers kan controleren. De RPC leest alleen `id` en filtert op exacte gebruiker, actieve status en lidmaatschap van de fotogroep. Bij een bedrijfsgebonden product moet de gebruiker ook toegang tot dat bedrijf hebben. Toets groepserfenis, eventuele aanvullende artikelregels en Odoo-recordregels in acceptatie. Als de omgeving het vereiste leesrecht niet beperkt kan aanbieden, kan een eigen afgeschermd Odoo-endpoint dezelfde beslissing leveren via een andere `IPhotoRights`-implementatie.
- Configureer de DC-host met een geldig LDAPS-certificaat en de juiste UPN-suffix. Gebruikers typen het gedeelte vóór de `@`. Laat `Directory:ReadUsers` leeg voor alle geldige identiteiten in die opstelling, of vul toegestane volledige UPN's in. Bestaande geauthenticeerde gebruikers kunnen cachehits en dossiers blijven lezen tijdens een Odoo-storing. Fotorecht wordt per upload opnieuw gecontroleerd.
- Controleer vóór productie welke interne referenties werkelijk voorkomen. Deze versie ondersteunt `1234-12345` en negen ASCII-cijfers. Dubbele matches worden getoond met Odoo-ID en bedrijf. Varianten met hetzelfde genormaliseerde referentienummer delen het voorgeschreven fysieke pad. Voor nieuwe dossiers gebruikt de app de schrijfwijze met streepje, bijvoorbeeld `90G/9015-01174`. Verifieer dat zulke gedeelde dossiers in jullie bedrijfsopzet wenselijk zijn.

[Odoo 18 externe API](https://www.odoo.com/documentation/18.0/developer/reference/external_api.html)

## TC27 en acceptatieprofiel

Vul de overrides in voor test-Odoo, test-AD en een afzonderlijke SMB-share via de VS Code-omgeving, omgevingsvariabelen of .NET User Secrets. Zet `Dossier:Configured` aan wanneer de testinstellingen compleet zijn.

```powershell
dotnet dev-certs https --trust
dotnet run --project src/DigDoss --launch-profile Acceptance
```

Voor de pc gebruikt dit profiel [https://localhost:7165](https://localhost:7165). Voor een scanner stel je bijvoorbeeld `ASPNETCORE_URLS=https://0.0.0.0:7165`, `AllowedHosts` en een vertrouwd testcertificaat in via Kestrel-configuratie. Gebruik op de scanner een intern DNS-adres met dezelfde certificaatnaam. `localhost` op de TC27 verwijst naar de scanner zelf. Laat MDM de interne CA installeren waar van toepassing.

Bij het eerste bezoek toont Digitaal Dossier een installatievoorstel. Met **Installeren** opent de browser het installatievenster zodra die optie beschikbaar is. Via het browsermenu kun je de app ook later toevoegen aan het startscherm of installeren op de pc. [Installatie van webapps in Chrome](https://web.dev/articles/customize-install)

Koppel op de TC27 een DataWedge-profiel aan Chrome. Zet **Keystroke Output** en **Send Characters as Events** aan. Open **Basic Data Formatting** en zet **Prefix to data** op `~DD~` en **Send ENTER key** aan. Laat **Send Enter as string** uit. Het prefix markeert het begin van de scan, ook wanneer iemand al in het zoekveld typt. Test dat de scan de bestaande invoer en preview vervangt en meteen zoekt, zowel met als zonder focus in het zoekveld. [Zebra Basic Data Formatting](https://techdocs.zebra.com/datawedge/latest/guide/process/bdf/) · [Zebra Keystroke Output](https://techdocs.zebra.com/datawedge/latest/guide/output/keystroke/)

Controleer op de TC27 dat **Foto toevoegen** of **Nieuw** de achtercamera opent en dat je met **Foto nemen** en **Bevestigen** een opname kunt opslaan. Geef Chrome cameratoegang als de site daarom vraagt. Als Chrome de camera in de app niet kan openen, gebruik je **Camera-app openen**. Test ook de PDF-preview. [Chrome Camera Capture](https://developer.chrome.com/blog/imagecapture/)

## Weekrapport en uploadherstel

```powershell
& "$env:ProgramFiles\DigDoss\DigDoss.exe" --audit-week 2026-W48 .\digdoss-2026-W48.csv
```

Weken volgen ISO 8601 en Europe/Brussels. De CSV bevat gebruikersidentiteiten en is bedoeld voor bevoegd beheer. Voor mail zet je `Dossier:Mail:Enabled` aan en configureer je de SMTP-host, poort, STARTTLS, afzender, ontvanger en `SendAt`. Standaard is de mail uit. De taak controleert vanaf het geconfigureerde tijdstip op maandag elke vijf minuten de vorige afgesloten week. Na acceptatie door SMTP registreert ze de week als verzonden. Een processtop tussen SMTP-acceptatie en de registratie kan een dubbele mail opleveren.

Bij een herstart controleert de service openstaande uploads. Bij een extern bestandsconflict bewaart ze de aanwezige bestanden en meldt ze het upload-ID. Tijdelijke bestanden beginnen met `.digdoss-` en staan buiten de gebruikerslijst. Onderzoek conflicten met de service gestopt. Correlatie gebeurt via upload-ID in de audit en het log. Windows-folderhandles blokkeren omwisselen van gevalideerde mappen tijdens app-I/O. Bestandshandles controleren op reparse-attributen en harde links direct op het geopende object. Verifieer op de doelshare de Windows-sharingsemantiek, paden en het gedrag bij een SMB-onderbreking.

## Stoppen, upgraden en verwijderen

Stop de service, maak een back-up van ProgramData en installeer de hogere MSI-versie. Controleer de geregistreerde Windows-service-identiteit, opstartmodus, ACL's en HTTPS na de upgrade. Start de service opnieuw. De installer beheert programmabestanden en de serviceregistratie. De configuratie, sleutels, audit en logs blijven onder ProgramData. Verwijder de app via Windows **Geïnstalleerde apps** of `msiexec.exe /x .\DigDoss-1.1.0-win-x64.msi`. ProgramData blijft beschikbaar voor archivering. Het installatiepakket voert geen acties uit op de dossiershare.

De build gebruikt SDK 10.0.404, runtime 10.0.15, WiX 5.0.2 en vastgelegde NuGet-lockbestanden. Het MSI-script maakt een self-contained build voor `win-x64`. Elke MSI-versie heeft een vaste ProductCode. Bouwlocatie en Windows Installer-metadata kunnen verschillen per build. De MSI-versie moet bij iedere uitgebrachte upgrade stijgen. Onderteken het installatiepakket via de interne releaseprocedure als het distributiebeleid dat vereist.
