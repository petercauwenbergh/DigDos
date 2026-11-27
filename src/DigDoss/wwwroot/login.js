'use strict';

const username = document.getElementById('Username');
const password = document.getElementById('Password');
const remember = document.getElementById('Remember');
const eye = document.getElementById('show-typed-password');
const output = document.getElementById('typed-password');
let typed = '';
let expected = null;

function updateAutocomplete() {
    username.autocomplete = remember.checked ? 'username' : 'off';
    password.autocomplete = remember.checked ? 'current-password' : 'off';
}

function updateReveal() {
    const canReveal = typed.length > 0 && typed === password.value && !password.matches(':autofill');
    eye.disabled = !canReveal;
    const visible = canReveal && eye.getAttribute('aria-pressed') === 'true';
    eye.setAttribute('aria-pressed', String(visible));
    output.textContent = visible ? typed : '';
    output.hidden = !visible;
}

// Keep the password input masked. Only mirror text from verified keyboard edits.
password.addEventListener('beforeinput', event => {
    expected = null;
    if (!event.isTrusted || event.isComposing) return;
    const value = password.value;
    let start = password.selectionStart;
    let end = password.selectionEnd;
    const hasUnknownText = value !== typed || password.matches(':autofill');
    if (hasUnknownText && (start !== 0 || end !== value.length)) return;

    if (event.inputType === 'insertText' && event.data && Array.from(event.data).length === 1) {
        expected = value.slice(0, start) + event.data + value.slice(end);
    } else if (!hasUnknownText && ['deleteContentBackward', 'deleteContentForward'].includes(event.inputType)) {
        if (start === end && event.inputType === 'deleteContentBackward')
            start -= Array.from(value.slice(0, start)).at(-1)?.length ?? 0;
        if (start === end && event.inputType === 'deleteContentForward')
            end += Array.from(value.slice(end))[0]?.length ?? 0;
        expected = value.slice(0, start) + value.slice(end);
    }
});

password.addEventListener('input', event => {
    typed = event.isTrusted && expected === password.value ? expected : '';
    expected = null;
    updateReveal();
});
eye.addEventListener('click', () => {
    eye.setAttribute('aria-pressed', String(eye.getAttribute('aria-pressed') !== 'true'));
    updateReveal();
});
function hideReveal() {
    eye.setAttribute('aria-pressed', 'false');
    updateReveal();
}
password.form.addEventListener('submit', hideReveal);
window.addEventListener('pagehide', hideReveal);
window.addEventListener('pageshow', event => {
    if (event.persisted) window.location.reload();
});
remember.addEventListener('change', updateAutocomplete);
updateAutocomplete();
