import { t } from './language.js';
'use strict';

const dialog = document.getElementById('path-dialog');
const address = document.getElementById('path-address');
const items = document.getElementById('path-items');
const warning = document.getElementById('path-error');
const select = document.getElementById('path-use');
let input;
let kind;
let request;

function row(label, action) {
    const item = document.createElement('li');
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'quiet';
    button.textContent = label;
    button.addEventListener('click', action);
    item.append(button);
    items.append(item);
}

function selectPath(path) {
    input.value = path;
    dialog.close();
    input.focus();
}

async function browse(path) {
    request?.abort();
    const call = new AbortController();
    request = call;
    select.disabled = true;
    items.replaceChildren();
    warning.hidden = true;
    const query = new URLSearchParams({ handler: 'Folders', folder: path, files: kind === 'file' });
    try {
        const response = await fetch('/admin?' + query, { signal: call.signal });
        if (!response.ok) throw new Error(t('De map is niet bereikbaar. Typ een ander serverpad.'));
        const listing = await response.json();
        address.value = listing.path;
        if (listing.parent) row(t('Bovenliggende map'), () => browse(listing.parent));
        for (const child of listing.items)
            row(child.name, () => child.isDirectory ? browse(child.path) : selectPath(child.path));
        select.disabled = kind === 'file';
    } catch (error) {
        if (call.signal.aborted) return;
        warning.textContent = error.message;
        warning.hidden = false;
    }
}

document.querySelectorAll('.choose-path').forEach(button => {
    button.addEventListener('click', () => {
        input = document.getElementById(button.dataset.for);
        kind = button.dataset.kind;
        address.value = kind === 'folder' ? input.value : '';
        dialog.showModal();
        browse(address.value);
    });
});
document.getElementById('browse-address').addEventListener('click', () => browse(address.value));
address.addEventListener('keydown', event => {
    if (event.key !== 'Enter') return;
    event.preventDefault();
    browse(address.value);
});
select.addEventListener('click', () => selectPath(address.value));
dialog.addEventListener('close', () => request?.abort());

function awaitRestart(status) {
    let attempts = 0;
    async function check() {
        attempts++;
        try {
            const response = await fetch('/admin?handler=ApplyStatus', { cache: 'no-store', signal: AbortSignal.timeout(4000) });
            if (response.ok && !response.redirected) {
                const state = await response.json();
                if (!state.pending) {
                    window.location.replace(state.error ? '/admin' : '/admin?applied=true');
                    return;
                }
            }
        } catch {
            // The listener is briefly unavailable while the app restarts.
        }
        if (attempts < 30) window.setTimeout(check, 1000);
        else status.textContent = t('Controleer of de app terug bereikbaar is. Gebruik het nieuwe adres als je het HTTPS-adres wijzigde.');
    }
    window.setTimeout(check, 1000);
}

const applying = document.getElementById('apply-status');
if (applying) awaitRestart(applying);

const form = document.querySelector('.admin-form');
const testOdoo = document.getElementById('test-odoo');
testOdoo?.addEventListener('click', async () => {
    const feedback = document.getElementById('odoo-test-feedback');
    const lastTest = document.getElementById('odoo-test-last');
    const time = lastTest.querySelector('time');
    const body = new URLSearchParams();
    for (const name of ['revision', '__RequestVerificationToken']) body.set(name, form.elements.namedItem(name).value);
    for (const field of testOdoo.closest('details').querySelectorAll('[name^="config."]'))
        body.set(field.name, field.value);

    testOdoo.disabled = true;
    feedback.hidden = false;
    feedback.className = 'notice';
    feedback.textContent = t('Odoo-verbinding wordt getest…');
    try {
        const response = await fetch(testOdoo.dataset.url, { method: 'POST', body });
        if (!response.ok || response.redirected) throw new Error();
        const result = await response.json();
        feedback.textContent = result.message;
        feedback.classList.add(result.success ? 'success' : 'error');
        time.dateTime = result.checkedAt;
        time.textContent = new Date(result.checkedAt).toLocaleString(document.documentElement.lang);
        lastTest.hidden = false;
    } catch {
        feedback.classList.add('error');
        feedback.textContent = t('De Odoo-test kon geen resultaat ophalen.');
    } finally {
        testOdoo.disabled = false;
    }
});
form?.addEventListener('submit', async event => {
    if (event.defaultPrevented) return;
    event.preventDefault();
    const feedback = document.getElementById('config-feedback');
    const button = form.querySelector('[type=submit]');
    button.disabled = true;
    feedback.hidden = true;
    let pending = false;
    try {
        const response = await fetch(form.action, {
            method: 'POST',
            headers: { 'X-DigDoss-Apply': '1' },
            body: new URLSearchParams(new FormData(form))
        });
        const result = await response.json();
        if (!response.ok || !result.pending) throw new Error(result.error || t('Toepassen is niet gelukt.'));
        pending = true;
        feedback.className = 'notice success';
        feedback.textContent = t('Instellingen opgeslagen. De app start opnieuw…');
        awaitRestart(feedback);
    } catch (error) {
        feedback.className = 'notice error';
        feedback.textContent = error.message;
    } finally {
        feedback.hidden = false;
        button.disabled = pending;
    }
});
