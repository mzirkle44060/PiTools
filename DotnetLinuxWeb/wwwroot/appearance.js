// Runs before the page shows, so that a dark page doesn't flash white first.
(() => {
    const root = document.documentElement;
    const dark = matchMedia('(prefers-color-scheme: dark)');

    const setAttribute = (name, value) => {
        // Only if it differs, because the observer below would never come to rest.
        if (root.getAttribute(name) !== value)
            root.setAttribute(name, value);
    };

    // The server can't know whether the device is dark, so it sends both themes and this picks one.
    const follow = () => {
        if (!root.dataset.day)
            return;
        setAttribute('data-theme', dark.matches ? root.dataset.night : root.dataset.day);
        setAttribute('data-bs-theme', dark.matches ? 'dark' : 'light');
    };
    follow();
    dark.addEventListener('change', follow);
    // Going to another page puts back what the server sent.
    new MutationObserver(follow).observe(root, { attributes: true });

    // Shows a choice right away. The Settings page calls it.
    window.showAppearance = (theme, isDark, day, night, icon) => {
        root.dataset.theme = theme;
        root.dataset.bsTheme = isDark ? 'dark' : 'light';
        if (day) {
            root.dataset.night = night;
            root.dataset.day = day;
        } else {
            delete root.dataset.day;
            delete root.dataset.night;
        }
        follow();
        for (const link of document.querySelectorAll('[data-app-icon]')) {
            const name = link.tagName === 'IMG' ? 'src' : 'href';
            link.setAttribute(name, link.getAttribute(name).replace(/icons\/\w+\./, `icons/${icon}.`));
        }
    };

    // The menus in the top row close like others do.
    const closeMenus = (except) => {
        for (const menu of document.querySelectorAll('details.menu[open]'))
            if (!menu.contains(except))
                menu.open = false;
    };
    document.addEventListener('click', event => closeMenus(event.target));
    document.addEventListener('keydown', event => {
        if (event.key !== 'Escape')
            return;
        document.querySelector('details.menu[open] > summary')?.focus();
        closeMenus(null);
    });
})();
