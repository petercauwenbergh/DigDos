const source = document.getElementById('ui-translations');
const messages = source ? JSON.parse(source.textContent) : {};

export function t(text) {
    return messages[text] ?? text;
}

