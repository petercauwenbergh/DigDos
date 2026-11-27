import { t } from './language.js';
'use strict';

const code = document.querySelector('#article-code');
const clearCode = document.querySelector('#clear-code');
function setSearchCode(value) {
    code.value = value;
    code.dispatchEvent(new Event('input', { bubbles: true }));
}
if (clearCode) {
    clearCode.hidden = !code.value;
    clearCode.addEventListener('click', () => setSearchCode(''));
}
code?.addEventListener('focus', () => code.select());
code?.form.addEventListener('submit', event => {
    code.value = code.value.trim();
    if (!code.value || /[\u0000-\u001f\u007f]/u.test(code.value)) {
        event.preventDefault();
        code.setCustomValidity(t('Voer een geldige barcode of artikelnummer in.'));
        code.reportValidity();
        return;
    }
    code.blur();
});

// The DataWedge prefix marks the start of a scan when the search field is being edited.
const scanPrefix = '~DD~';
let scan = null;
let prefixKeys = '';
let lastScanKey = 0;
if (code) document.addEventListener('keydown', event => {
    const editable = event.target.closest?.('input, textarea, select, [contenteditable]');
    if (event.defaultPrevented || event.isComposing || event.ctrlKey || event.altKey || event.metaKey ||
        (editable && editable !== code) || document.querySelector('dialog[open]') ||
        event.key === 'Escape' || event.key === 'Tab') {
        scan = null;
        prefixKeys = '';
        return;
    }

    if (event.timeStamp - lastScanKey > 1500) {
        scan = null;
        prefixKeys = '';
    }
    if (event.key.length === 1) {
        lastScanKey = event.timeStamp;
        if (prefixKeys !== null && (editable === code || scan === null || scan.length < scanPrefix.length)) {
            prefixKeys = (prefixKeys + event.key).slice(-scanPrefix.length);
            if (prefixKeys === scanPrefix) {
                event.preventDefault();
                scan = '';
                prefixKeys = null;
                setSearchCode('');
                code.blur();
                return;
            }
        }
    } else if (prefixKeys !== null && event.key !== 'Shift') {
        prefixKeys = '';
    }

    if (editable === code) return;
    if (event.key === 'Enter' && scan !== null) {
        event.preventDefault();
        const scanned = scan.length <= code.maxLength ? scan.trim() : '';
        scan = null;
        prefixKeys = '';
        if (!scanned) return;
        setSearchCode(scanned);
        code.form.requestSubmit();
    } else if (event.key.length === 1 && (event.key !== ' ' || scan !== null)) {
        event.preventDefault();
        if (scan === null) {
            scan = '';
            setSearchCode('');
        }
        if (scan.length <= code.maxLength) scan += event.key;
    }
});

const files = Array.from(document.querySelectorAll('[data-file]'));
const params = new URLSearchParams(location.search);
const previous = document.querySelector('#previous');
const next = document.querySelector('#next');
const preview = document.querySelector('#preview');
const filename = document.querySelector('#current-file');
let pdfTask;
let selected = Math.max(0, files.findIndex(file => file.dataset.file === params.get('bestand')));

function clearPreview() {
    if (pdfTask) void pdfTask.destroy().catch(() => {});
    pdfTask = undefined;
    preview?.replaceChildren();
}

code?.addEventListener('input', () => {
    clearCode.hidden = !code.value;
    code.setCustomValidity('');
    if (code.value.trim() || !preview) return;

    clearPreview();
    selected = -1;
    filename.textContent = '';
    previous.disabled = next.disabled = true;
    for (const file of files) file.setAttribute('aria-pressed', 'false');
});
window.addEventListener('pageshow', () => {
    if (clearCode) clearCode.hidden = !code.value;
});

function selectFile(index) {
    const item = files[index];
    if (!item || !code?.value.trim()) return;
    clearPreview();
    selected = index;
    for (const [i, file] of files.entries()) {
        file.setAttribute('aria-pressed', String(i === index));
    }
    item.scrollIntoView({ block: 'nearest', container: 'nearest' });
    previous.disabled = index === 0;
    next.disabled = index === files.length - 1;
    const { file, kind } = item.dataset;
    filename.textContent = file;
    const url = new URL(item.dataset.url, location.origin);
    url.searchParams.set('name', file);
    if (kind === 'image') {
        const image = new Image();
        image.src = url;
        image.alt = file;
        image.addEventListener('error', () => {
            const error = document.createElement('p');
            error.textContent = t('Het voorbeeld kon niet worden geladen.');
            image.replaceWith(error);
        });
        preview.append(image);
    } else {
        const link = document.createElement('a');
        link.className = 'quiet';
        if (kind === 'pdf') {
            const pages = document.createElement('div');
            pages.className = 'pdf-pages';
            preview.append(pages);
            void renderPdf(url, pages);
            link.target = '_blank';
            link.rel = 'noopener';
            link.textContent = t('PDF openen');
        } else {
            url.searchParams.set('download', 'true');
            link.textContent = t('Bestand downloaden');
        }
        link.href = url;
        preview.append(link);
    }
}

async function renderPdf(url, host) {
    host.textContent = t('PDF laden…');
    try {
        const pdfjs = await import('./pdfjs/build/pdf.min.mjs');
        if (!host.isConnected) return;
        const base = new URL('./pdfjs/', import.meta.url);
        pdfjs.GlobalWorkerOptions.workerSrc = new URL('build/pdf.worker.min.mjs', base).href;
        pdfTask = pdfjs.getDocument({
            url: url.href,
            cMapUrl: new URL('cmaps/', base).href,
            cMapPacked: true,
            standardFontDataUrl: new URL('standard_fonts/', base).href,
            wasmUrl: new URL('wasm/', base).href,
            iccUrl: new URL('iccs/', base).href,
            maxImageSize: 32000000
        });
        const pdf = await pdfTask.promise;
        if (!host.isConnected) return;
        let number = 1;
        const canvas = document.createElement('canvas');
        const controls = document.createElement('div');
        controls.className = 'inline pdf-controls';
        const back = document.createElement('button');
        const forward = document.createElement('button');
        const count = document.createElement('span');
        back.type = forward.type = 'button';
        back.className = forward.className = 'quiet';
        back.textContent = '←';
        forward.textContent = '→';
        back.setAttribute('aria-label', t('Vorige PDF-pagina'));
        forward.setAttribute('aria-label', t('Volgende PDF-pagina'));
        count.setAttribute('aria-live', 'polite');
        controls.append(back, count, forward);
        host.replaceChildren(canvas);
        if (pdf.numPages > 1) host.append(controls);
        async function draw() {
            back.disabled = forward.disabled = true;
            try {
                const page = await pdf.getPage(number);
                if (!host.isConnected) return;
                const width = page.getViewport({ scale: 1 }).width;
                const viewport = page.getViewport({ scale: Math.min(2, 1280 / width) });
                canvas.width = Math.ceil(viewport.width);
                canvas.height = Math.ceil(viewport.height);
                await page.render({ canvas, viewport }).promise;
                count.textContent = t('Pagina {0} van {1}').replace('{0}', number).replace('{1}', pdf.numPages);
                canvas.setAttribute('aria-label', count.textContent);
                back.disabled = number <= 1;
                forward.disabled = number >= pdf.numPages;
            } catch {
                if (host.isConnected) host.textContent = t('PDF-voorbeeld niet beschikbaar.');
            }
        }
        back.addEventListener('click', () => { number--; void draw(); });
        forward.addEventListener('click', () => { number++; void draw(); });
        await draw();
    } catch {
        if (host.isConnected) host.textContent = t('PDF-voorbeeld niet beschikbaar.');
    }
}

files.forEach((item, i) => item.addEventListener('click', () => selectFile(i)));
previous?.addEventListener('click', () => selectFile(selected - 1));
next?.addEventListener('click', () => selectFile(selected + 1));
if (files.length) selectFile(selected);

const notice = document.querySelector('#save-notice');
if (notice && sessionStorage.getItem('digdoss-saved') === location.search) {
    notice.hidden = false;
    sessionStorage.removeItem('digdoss-saved');
}

const input = document.querySelector('#photo-file');
if (input) {
    const dialog = document.querySelector('#photo-dialog');
    const form = document.querySelector('#upload-form');
    const image = document.querySelector('#photo-preview');
    const video = document.querySelector('#photo-camera');
    const opening = document.querySelector('#photo-opening');
    const capture = document.querySelector('#photo-capture');
    const native = document.querySelector('#photo-native');
    const error = document.querySelector('#photo-error');
    const confirm = document.querySelector('#photo-confirm');
    const retake = document.querySelector('#photo-retake');
    const cancel = document.querySelector('#photo-cancel');
    let file;
    let objectUrl;
    let id;
    let busy = false;
    let saved = false;
    let attempt = 0;

    function stopCamera() {
        attempt++;
        video.srcObject?.getTracks().forEach(track => track.stop());
        video.srcObject = null;
        video.hidden = opening.hidden = capture.hidden = true;
        capture.disabled = true;
    }

    function clearPhoto() {
        if (objectUrl) URL.revokeObjectURL(objectUrl);
        image.removeAttribute('src');
        image.hidden = retake.hidden = confirm.hidden = true;
        objectUrl = file = id = undefined;
    }

    function showPhoto(photo) {
        stopCamera();
        clearPhoto();
        file = photo;
        id = crypto.randomUUID();
        objectUrl = URL.createObjectURL(file);
        image.src = objectUrl;
        image.hidden = retake.hidden = confirm.hidden = false;
        native.hidden = error.hidden = true;
        confirm.focus();
    }

    function showCameraFallback(message) {
        stopCamera();
        error.textContent = message;
        error.hidden = native.hidden = false;
        native.focus();
    }

    function pick() {
        input.value = '';
        input.click();
    }

    async function openCamera() {
        if (!dialog.open) dialog.showModal();
        stopCamera();
        clearPhoto();
        error.hidden = native.hidden = true;

        if (!navigator.mediaDevices?.getUserMedia) {
            showCameraFallback(t('Open de camera-app om een foto te nemen.'));
            pick();
            return;
        }

        opening.hidden = false;
        const current = attempt;
        try {
            const stream = await navigator.mediaDevices.getUserMedia({
                audio: false,
                video: { facingMode: { ideal: 'environment' }, width: { ideal: 1920 }, height: { ideal: 1080 } }
            });
            if (current !== attempt || !dialog.open) {
                stream.getTracks().forEach(track => track.stop());
                return;
            }

            video.srcObject = stream;
            video.hidden = false;
            await video.play();
            if (current !== attempt || !dialog.open) return;
            opening.hidden = true;
            capture.hidden = capture.disabled = false;
            capture.focus();
        } catch (failure) {
            if (current !== attempt || !dialog.open) return;
            showCameraFallback(failure.name === 'NotAllowedError'
                ? t('Chrome heeft geen cameratoegang. Open de camera-app of geef de site toegang.')
                : t('De camera kon niet worden geopend. Probeer de camera-app.'));
        }
    }

    document.querySelector('#photo-new').addEventListener('click', openCamera);
    retake.addEventListener('click', openCamera);
    native.addEventListener('click', pick);
    function closePhotoDialog() {
        stopCamera();
        clearPhoto();
        dialog.close();
    }

    cancel.addEventListener('click', closePhotoDialog);
    dialog.addEventListener('cancel', event => {
        event.preventDefault();
        if (!busy) closePhotoDialog();
    });
    window.addEventListener('pagehide', () => {
        if (dialog.open) closePhotoDialog();
    });

    capture.addEventListener('click', () => {
        const width = video.videoWidth;
        const height = video.videoHeight;
        if (!width || !height) return;
        const scale = Math.min(1, Number(dialog.dataset.maxWidth) / width, Number(dialog.dataset.maxHeight) / height,
            Math.sqrt(Number(dialog.dataset.maxPixels) / (width * height)));
        const frame = document.createElement('canvas');
        frame.width = Math.max(1, Math.floor(width * scale));
        frame.height = Math.max(1, Math.floor(height * scale));
        frame.getContext('2d').drawImage(video, 0, 0, frame.width, frame.height);
        capture.disabled = true;
        const current = attempt;
        frame.toBlob(blob => {
            if (current !== attempt || !dialog.open) return;
            if (blob) showPhoto(new File([blob], 'opname.jpg', { type: 'image/jpeg' }));
            else showCameraFallback(t('De opname lukte niet. Probeer de camera-app.'));
        }, 'image/jpeg', 0.92);
    });

    input.addEventListener('change', () => {
        if (dialog.open && input.files.length) showPhoto(input.files[0]);
    });

    form.addEventListener('submit', async event => {
        event.preventDefault();
        if (!file || busy || saved) return;
        busy = true;
        confirm.disabled = retake.disabled = cancel.disabled = true;
        confirm.textContent = t('Opslaan…');
        error.hidden = true;
        try {
            const body = new FormData();
            body.set('photo', file);
            const response = await fetch(form.action, {
                method: 'POST',
                body,
                headers: { 'X-CSRF-TOKEN': form.elements.__RequestVerificationToken.value, 'X-Upload-Id': id },
                signal: AbortSignal.timeout(90000)
            });
            if (response.status === 401) throw new Error(t('Je sessie is verlopen. Meld je aan in een nieuw tabblad en probeer opnieuw.'));
            const result = await response.json().catch(() => ({}));
            if (!response.ok || !result.file) throw new Error(result.message ?? t('Opslaan is tijdelijk niet gelukt. Probeer opnieuw.'));
            saved = true;
            confirm.textContent = t('Opgeslagen');
            const destination = new URL(location.href);
            destination.searchParams.set('bestand', result.file);
            sessionStorage.setItem('digdoss-saved', destination.search);
            if (destination.href === location.href) location.reload();
            else location.replace(destination);
        } catch (failure) {
            error.textContent = failure instanceof TypeError || failure.name === 'TimeoutError'
                ? t('De verbinding is onderbroken. Probeer dezelfde opname opnieuw te versturen.') : failure.message;
            error.hidden = false;
        } finally {
            busy = false;
            if (!saved) {
                confirm.disabled = retake.disabled = cancel.disabled = false;
                confirm.textContent = t('Bevestigen');
            }
        }
    });
}

const statusButton = document.querySelector('#status-button');
const statusDialog = document.querySelector('#status-dialog');
const statusDot = document.querySelector('#status-dot');
const statusLabel = document.querySelector('#status-label');
const statusDetails = document.querySelector('#status-details');
const statusSummary = document.querySelector('#status-summary');
const dateFormat = new Intl.DateTimeFormat(document.documentElement.lang, { dateStyle: 'short', timeStyle: 'medium', timeZone: 'Europe/Brussels' });

function renderStatus(data, web) {
    const color = data?.color ?? 'red';
    const label = color === 'green' ? t('Online') : color === 'orange' ? t('Offline modus') : t('Beperkt beschikbaar');
    statusDot.dataset.color = color;
    statusLabel.textContent = label;
    statusButton.setAttribute('aria-label', t('Systeemstatus') + ' · ' + label);
    const reach = value => value === true ? t('Bereikbaar') : value === false ? t('Onbereikbaar') : t('Onbekend');
    const time = value => value ? dateFormat.format(new Date(value)) : '—';
    const right = statusDialog.dataset.photoRight;
    statusSummary.textContent = web === t('Afgesloten sessie') ? t('Meld je opnieuw aan om de systeemstatus op te vragen.') :
        !data ? t('De achterliggende systemen hebben een onbekende status.') :
        color === 'orange' ? t('Artikelen uit de cache en hun bestanden zijn beschikbaar. Nieuwe artikelen en fotorechten vereisen Odoo.') :
        data.share === false ? t('Dossierbestanden zijn tijdelijk onbeschikbaar. Artikelinformatie kan beschikbaar blijven.') :
        data.odoo === false ? t('Odoo is onbereikbaar en er zijn geen beschikbare artikelen in de cache.') :
        color === 'green' ? t('Artikelen zoeken en dossierbestanden bekijken.') +
            (right === 'Allowed' ? (' ' + t('Bij dit artikel kun je een foto toevoegen.')) :
                right === 'Unavailable' ? (' ' + t('Het fotorecht voor dit artikel kon niet worden gecontroleerd.')) : '') : t('De server controleert de verbindingen.');
    statusDetails.replaceChildren();
    for (const [term, value] of [
        [t('Webserver'), web], [t('Dossieropslag'), reach(data?.share)], ['Odoo', reach(data?.odoo)],
        [t('Laatste controle'), time(data?.checkedAt)], [t('Laatste catalogusvernieuwing'), time(data?.lastSuccess)],
        [t('Artikelen in cache'), data?.count ?? '—'],
        [t('Catalogus'), !data ? t('Onbekend') : data.failed ? t('Laatste vernieuwing mislukt') : !data.lastSuccess ?
            t('Eerste lading bezig') : data.count === 0 ? t('Leeg') : t('Beschikbaar')]
    ]) {
        const key = document.createElement('dt');
        const description = document.createElement('dd');
        key.textContent = term;
        description.textContent = value;
        statusDetails.append(key, description);
    }
}

let checking = false;
async function checkStatus() {
    if (checking) return;
    checking = true;
    try {
        const response = await fetch('/api/status', { cache: 'no-store', signal: AbortSignal.timeout(4500) });
        if (response.status === 401) renderStatus(null, t('Afgesloten sessie'));
        else if (response.ok) renderStatus(await response.json(), t('Bereikbaar'));
        else renderStatus(null, t('Tijdelijk onbeschikbaar'));
    } catch {
        renderStatus(null, t('Onbereikbaar'));
    } finally { checking = false; }
}

statusButton.addEventListener('click', () => { statusDialog.showModal(); checkStatus(); });
window.addEventListener('online', checkStatus);
window.addEventListener('offline', () => renderStatus(null, t('Onbereikbaar')));
checkStatus();
setInterval(checkStatus, 10000);
