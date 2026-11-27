const assert = require('node:assert/strict');
const { mkdir, mkdtemp, readFile, writeFile, rename, rm, symlink, link } = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.env.DIGDOSS_PLAYWRIGHT || 'playwright-core');

const base = 'https://localhost:7164';
if (!process.env.DIGDOSS_SMOKE_HOME) throw new Error('DIGDOSS_SMOKE_HOME moet naar een aparte demo-installatie wijzen.');
const local = path.join(path.resolve(process.env.DIGDOSS_SMOKE_HOME), '.local');
const share = path.join(local, 'dossiers');
const emptyFolder = path.join(share, '00G', '0012-00003');
const photoFolder = path.join(share, '12G', '1234-12345');
const offline = path.join(local, 'odoo.offline');
const revoked = path.join(local, 'foto.revoke');
const refreshFailure = path.join(local, 'refresh.fail');

async function visible(page, text) {
    await page.getByText(text, { exact: true }).first().waitFor();
}

async function login(page, user) {
    await page.goto(base);
    await page.getByLabel('Gebruikersnaam').fill(user);
    await page.getByLabel('Wachtwoord', { exact: true }).fill('lokaal');
    await page.getByRole('button', { name: 'Aanmelden', exact: true }).click();
    await page.getByLabel('Artikelnummer of barcode').waitFor();
}

async function find(page, code, scan) {
    const field = page.getByLabel('Artikelnummer of barcode');
    await field.fill(code);
    if (scan) await field.press('Enter');
    else await page.getByRole('button', { name: 'Zoeken' }).click();
}

function pdf() {
    const content = 'q 1 0 0 rg 20 20 160 160 re f Q';
    const items = [
        '<< /Type /Catalog /Pages 2 0 R >>',
        '<< /Type /Pages /Kids [3 0 R 5 0 R] /Count 2 >>',
        '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R >>',
        '<< /Length ' + content.length + ' >>\nstream\n' + content + '\nendstream',
        '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R >>'
    ];
    let result = '%PDF-1.4\n';
    const entries = [];
    items.forEach((item, i) => {
        entries.push(String(result.length).padStart(10, '0') + ' 00000 n \n');
        result += (i + 1) + ' 0 obj\n' + item + '\nendobj\n';
    });
    const xref = result.length;
    return result + 'xref\n0 6\n0000000000 65535 f \n' + entries.join('') +
        'trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n' + xref + '\n%%EOF\n';
}

async function main() {
    const browser = await chromium.launch({
        channel: 'chrome',
        executablePath: process.env.DIGDOSS_CHROME,
        args: ['--disable-crash-reporter', '--use-fake-device-for-media-stream', '--use-fake-ui-for-media-stream']
    });
    const state = await mkdtemp(path.join(local, 'smoke-'));
    const parkedShare = path.join(state, 'dossiers');
    const parkedOriginal = path.join(state, 'original');
    const photo = await browser.newContext({ viewport: { width: 393, height: 760 }, isMobile: true,
        hasTouch: true, deviceScaleFactor: 2, ignoreHTTPSErrors: true });
    await photo.grantPermissions(['camera'], { origin: base });
    const reader = await browser.newContext({ ignoreHTTPSErrors: true });
    const page = await photo.newPage();
    page.on('pageerror', error => console.error('Browser error', error));
    const clean = [];
    try {
        await rename(share, parkedOriginal);
        clean.push(async () => { await rm(share, { recursive: true, force: true }); await rename(parkedOriginal, share); });
        await mkdir(emptyFolder, { recursive: true });

        const anonymous = await photo.request.get(base + '/api/dossiers/3/bestand?name=test.pdf');
        assert.equal(anonymous.status(), 401);
        await page.goto(base);
        const installOffer = page.getByRole('complementary', { name: 'Digitaal Dossier installeren' });
        await installOffer.waitFor();
        await installOffer.getByRole('button', { name: 'Later' }).click();
        await installOffer.waitFor({ state: 'hidden' });
        await login(page, 'foto');
        assert.equal(await installOffer.isVisible(), false);
        const search = page.getByLabel('Artikelnummer of barcode');
        assert(await search.evaluate(field => document.activeElement !== field));
        assert((await search.boundingBox()).y < 100);
        assert.equal(await page.getByRole('heading', { name: 'Digitaal Dossier', exact: true }).count(), 0);
        await visible(page, 'Online');
        await page.keyboard.type('9015-01174');
        await page.keyboard.press('Enter');
        await visible(page, 'Montagebeugel gegalvaniseerd');
        assert(await search.evaluate(field => document.activeElement !== field));
        await search.fill('oude invoer');
        await search.press('End');
        await page.keyboard.type('~DD~');
        assert.equal(await search.inputValue(), '');
        await page.keyboard.type('5412345678922');
        await page.keyboard.press('Enter');
        await visible(page, 'Koppelstuk RVS');
        assert.equal(await search.inputValue(), '5412345678922');
        assert(await search.evaluate(field => document.activeElement !== field));
        await visible(page, 'Geen resultaat');

        const addPhoto = page.getByRole('button', { name: 'Foto toevoegen', exact: true });
        const dialog = page.getByRole('dialog', { name: 'Nieuwe dossierfoto' });
        const takePhoto = page.getByRole('button', { name: 'Foto nemen', exact: true });
        await addPhoto.click();
        await dialog.waitFor();
        await page.locator('#photo-camera').waitFor();
        await takePhoto.click();
        await page.getByAltText('Voorbeeld van de opname').waitFor();
        assert(await page.locator('#photo-camera').evaluate(video => video.srcObject === null));
        await page.getByRole('button', { name: 'Opnieuw nemen' }).click();
        await page.locator('#photo-camera').waitFor();
        await page.getByRole('button', { name: 'Annuleren' }).click();
        await dialog.waitFor({ state: 'hidden' });
        assert(await page.locator('#photo-camera').evaluate(video => video.srcObject === null));
        await addPhoto.click();
        await takePhoto.click();
        await page.getByAltText('Voorbeeld van de opname').waitFor();
        await writeFile(revoked, '', { flag: 'wx' });
        clean.push(() => rm(revoked, { force: true }));
        await page.getByRole('button', { name: 'Bevestigen' }).click();
        await visible(page, 'Je hebt geen fotorecht voor dit artikel.');
        assert(await page.getByAltText('Voorbeeld van de opname').isVisible());
        await rm(revoked);
        await page.getByRole('button', { name: 'Bevestigen' }).click();
        await visible(page, 'Opgeslagen');
        await page.locator('#preview img').waitFor();
        assert.equal(await page.locator('#current-file').textContent(), '123412345.png');
        const image = await photo.request.get(base + '/api/dossiers/3/bestand?name=123412345.png');
        assert.equal(image.headers()['content-type'], 'image/png');
        const pngSignature = Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]);
        assert.deepEqual((await image.body()).subarray(0, 8), pngSignature);
        assert.deepEqual((await readFile(path.join(photoFolder, '123412345.png'))).subarray(0, 8), pngSignature);

        const fallback = await photo.newPage();
        await fallback.addInitScript(() => {
            navigator.mediaDevices.getUserMedia = () => Promise.reject(new DOMException('Test', 'NotAllowedError'));
        });
        await fallback.goto(base + '/?code=123412345');
        await fallback.getByRole('button', { name: 'Nieuw', exact: true }).click();
        await fallback.getByText('Chrome heeft geen cameratoegang. Open de camera-app of geef de site toegang.').waitFor();
        const nativeChooser = fallback.waitForEvent('filechooser');
        await fallback.getByRole('button', { name: 'Camera-app openen' }).click();
        assert.equal(await (await nativeChooser).element().getAttribute('capture'), 'environment');
        await fallback.close();

        await writeFile(path.join(photoFolder, 'voorbeeld.pdf'), pdf());
        await writeFile(path.join(photoFolder, 'notitie.txt'), 'tekst');
        const outside = path.join(state, 'afgeschermd.txt');
        await writeFile(outside, 'Testbestand buiten de dossiermap');
        const linked = path.join(photoFolder, 'hardlink.txt');
        await link(outside, linked);
        assert.equal((await photo.request.get(base + '/api/dossiers/3/bestand?name=hardlink.txt')).status(), 404);
        await rm(linked);
        await find(page, '123412345', false);
        await visible(page, 'Koppelstuk RVS');
        await page.getByRole('button', { name: 'voorbeeld.pdf PDF' }).click();
        await visible(page, 'Pagina 1 van 2');
        await page.getByRole('button', { name: 'Volgende PDF-pagina' }).click();
        await visible(page, 'Pagina 2 van 2');
        await page.getByRole('button', { name: 'Vorige', exact: true }).click();
        assert.equal(await page.locator('#current-file').textContent(), 'notitie.txt');
        await page.getByRole('link', { name: 'Bestand downloaden' }).waitFor();
        const pdfButton = page.getByRole('button', { name: 'voorbeeld.pdf PDF' });
        await pdfButton.click();
        await visible(page, 'Pagina 1 van 2');
        await page.getByLabel('Artikelnummer of barcode').fill('');
        assert.equal(await page.locator('#preview > *').count(), 0);
        assert.equal(await page.locator('#current-file').textContent(), '');
        assert.equal(await page.locator('[data-file][aria-pressed=true]').count(), 0);
        assert(await page.getByRole('button', { name: 'Vorige', exact: true }).isDisabled());
        assert(await page.getByRole('button', { name: 'Volgende', exact: true }).isDisabled());
        await pdfButton.click();
        assert.equal(await page.locator('#preview > *').count(), 0);
        await find(page, '0012-00003', false);
        await visible(page, 'Geen bestanden');
        await mkdir(path.join(state, 'outside'));
        await symlink(path.join(state, 'outside'), path.join(share, '90G'), 'junction');
        await find(page, '9015-01174', true);
        await visible(page, 'Dossieropslag tijdelijk onbereikbaar.');
        await rm(path.join(share, '90G'));
        await find(page, 'DUBBEL', true);
        await visible(page, 'Meerdere artikelen gevonden');

        const reading = await reader.newPage();
        await login(reading, 'lezer');
        await find(reading, '123412345', false);
        await visible(reading, 'Koppelstuk RVS');
        assert.equal(await reading.getByRole('button', { name: /^(Nieuw|Foto toevoegen)$/u }).count(), 0);

        await writeFile(refreshFailure, '', { flag: 'wx' });
        clean.push(() => rm(refreshFailure, { force: true }));
        // The photo form supplies the same token used by the local refresh endpoint.
        const token = await page.locator('header input[name=__RequestVerificationToken]').inputValue();
        const refresh = await photo.request.post(base + '/api/demo/refresh', { headers: { 'X-CSRF-TOKEN': token } });
        assert.equal(refresh.status(), 200);
        assert.equal((await (await photo.request.get(base + '/api/status')).json()).failed, true);

        await writeFile(offline, '', { flag: 'wx' });
        clean.push(() => rm(offline, { force: true }));
        await visible(page, 'Offline modus');
        await page.getByRole('button', { name: 'Systeemstatus · Offline modus' }).click();
        await visible(page, 'Odoo');
        await page.getByRole('button', { name: 'Sluiten' }).click();
        await find(page, '9015-01174', true);
        await visible(page, 'Montagebeugel gegalvaniseerd');
        await find(page, 'nieuw-onbekend', true);
        await visible(page, 'Odoo tijdelijk onbereikbaar.');
        await rename(share, parkedShare);
        clean.push(async () => { await rename(parkedShare, share).catch(error => { if (error.code !== 'ENOENT') throw error; }); });
        await visible(page, 'Beperkt beschikbaar');
        await page.getByRole('button', { name: 'Systeemstatus · Beperkt beschikbaar' }).click();
        await visible(page, 'Dossierbestanden zijn tijdelijk onbeschikbaar. Artikelinformatie kan beschikbaar blijven.');
        await page.getByRole('button', { name: 'Sluiten' }).click();
        await rename(parkedShare, share);
        await rm(offline);
        await visible(page, 'Online');
        await page.route('**/api/status', route => route.abort('timedout'));
        await visible(page, 'Beperkt beschikbaar');
        await page.getByRole('button', { name: 'Systeemstatus · Beperkt beschikbaar' }).click();
        await visible(page, 'De achterliggende systemen hebben een onbekende status.');
        await page.getByRole('button', { name: 'Sluiten' }).click();
        await page.unroute('**/api/status');
        await visible(page, 'Online');
        console.log('Chrome mobiele viewport: login, zoeken, foto, PDF, download, rechten en drie statuskleuren geslaagd.');
    } finally {
        await browser.close();
        for (const undo of clean.reverse()) await undo();
        await rm(state, { recursive: true, force: true });
    }
}

main().catch(error => { console.error(error); process.exitCode = 1; });
