// The chat window's typing, scrolling and memory. What was typed stays here until it is sent.
const windows = new WeakMap();
const store = (name, value) => {
    try {
        if (value === undefined) return sessionStorage.getItem(name) ?? '';
        if (value) sessionStorage.setItem(name, value); else sessionStorage.removeItem(name);
    } catch { /* Without storage, it only forgets. */ }
    return '';
};
const phone = matchMedia('(max-width: 640.98px)');
const touch = matchMedia('(pointer: coarse)');

export function start(root, page) {
    const stop = new AbortController();
    const state = { page, stop, stick: true, sending: false };
    windows.set(root, state);
    const on = (target, name, action, options) => target.addEventListener(name, action, { signal: stop.signal, ...options });
    const text = () => root.querySelector('[data-text]');

    const grow = box => { box.style.height = 'auto'; box.style.height = `${Math.min(box.scrollHeight + 2, 160)}px`; };
    const send = async () => {
        const box = text();
        if (!box?.value.trim() || state.sending || !root.querySelector('[data-send]')) return;
        const typed = box.value;
        state.sending = true;
        state.stick = true;
        box.value = '';
        grow(box);
        try {
            if (await page.invokeMethodAsync('SayAsync', typed)) store('claude-draft', '');
            else if (text() && !text().value) { text().value = typed; grow(text()); }
        } finally { state.sending = false; }
    };

    on(root, 'keydown', e => {
        // Enter makes a new line on a phone, which has no other key for it. While choosing Chinese or Japanese characters, it chooses.
        if (e.target.matches?.('[data-text]') && e.key === 'Enter' && !e.shiftKey && !e.isComposing && !touch.matches) { e.preventDefault(); send(); }
        else if (e.key === 'Escape' && root.classList.contains('open')) { e.preventDefault(); page.invokeMethodAsync('CloseAsync'); }
    });
    on(root, 'click', e => { if (e.target.closest('[data-send]')) send(); });
    on(root, 'input', e => { if (e.target.matches('[data-text]')) { grow(e.target); store('claude-draft', e.target.value); } });

    // The keyboard stays in the window when the button that was just used goes away.
    on(document, 'focusin', e => { state.inside = root.contains(e.target); });
    on(document, 'pointerdown', e => { state.inside = root.contains(e.target); });

    // Follows new text, unless somebody scrolled up to read.
    on(root, 'scroll', e => { const t = e.target; if (t.matches?.('[data-talk]')) state.stick = t.scrollHeight - t.scrollTop - t.clientHeight < 60; }, { capture: true });
    const watch = new MutationObserver(() => {
        const box = text(), talk = root.querySelector('[data-talk]');
        if (box !== state.box) {
            state.box = box;
            if (box) {
                box.value = store('claude-draft');
                grow(box);
                state.stick = true;
                if (!touch.matches && state.inside) box.focus();
            }
        }
        // Not while somebody is typing something else.
        const password = root.querySelector('input[type=password]');
        if (password && password !== state.password && state.inside && !touch.matches && !box?.value) password.focus();
        state.password = password;
        if (state.inside && document.activeElement === document.body && root.classList.contains('open'))
            (touch.matches ? talk : box)?.focus({ preventScroll: true });
        if (talk && state.stick) talk.scrollTop = talk.scrollHeight;
        document.documentElement.classList.toggle('claude-covers', phone.matches && root.classList.contains('open'));
    });
    watch.observe(root, { childList: true, subtree: true, characterData: true, attributes: true, attributeFilter: ['class'] });
    on(stop.signal, 'abort', () => { watch.disconnect(); document.documentElement.classList.remove('claude-covers'); }, { signal: undefined });

    // A phone's keyboard covers part of the page without telling the page's styles.
    const view = window.visualViewport;
    const fit = () => { root.style.setProperty('--seen', `${view.height}px`); root.style.setProperty('--seen-top', `${view.offsetTop}px`); };
    if (view) { fit(); on(view, 'resize', fit); on(view, 'scroll', fit); }
    return `${store('claude-open')} ${store('claude-large')}`;
}

export function remember(root, open, large) {
    store('claude-open', open ? 'open' : '');
    store('claude-large', large ? 'large' : '');
    if (!open) root.querySelector('.bubble')?.focus({ preventScroll: true });
}

export function draft(root, question) {
    store('claude-draft', question);
    const box = root.querySelector('[data-text]');
    if (box) { box.value = question; box.dispatchEvent(new Event('input', { bubbles: true })); box.focus(); }
}

export function stop(root) {
    windows.get(root)?.stop.abort();
}
