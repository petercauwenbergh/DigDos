'use strict';

const offer = document.getElementById('install-offer');
const showOffer = !window.matchMedia('(display-mode: standalone)').matches && !navigator.standalone;
let alreadyOffered = false;

try {
    alreadyOffered = localStorage.getItem('digdoss-install-offered') === 'true';
} catch {
    // The offer can still be dismissed in the current page if browser storage is blocked.
}

if (showOffer && !alreadyOffered) {
    let installPrompt;
    const help = document.getElementById('install-help');
    const install = document.getElementById('install-start');

    window.addEventListener('beforeinstallprompt', event => {
        if (offer.hidden) return;
        event.preventDefault();
        installPrompt = event;
    });

    window.addEventListener('appinstalled', () => { offer.hidden = true; });
    document.getElementById('install-dismiss').addEventListener('click', () => { offer.hidden = true; });
    install.addEventListener('click', async () => {
        if (!installPrompt) {
            help.hidden = false;
            return;
        }

        const prompt = installPrompt;
        installPrompt = undefined;
        install.disabled = true;
        try {
            await prompt.prompt();
            offer.hidden = true;
        } catch {
            help.hidden = false;
        } finally {
            install.disabled = false;
        }
    });

    offer.hidden = false;
    try { localStorage.setItem('digdoss-install-offered', 'true'); } catch {}
}
