(() => {
    const announce = () => {
        const theme = document.documentElement.dataset.theme;
        for (const button of document.querySelectorAll('[data-theme-toggle]')) {
            const isDark = theme === 'dark';
            const label = isDark ? 'Use light theme' : 'Use dark theme';
            button.setAttribute('aria-pressed', String(isDark));
            button.setAttribute('aria-label', label);
            button.title = label;
            const icon = button.querySelector('[data-theme-icon]');
            if (icon) icon.textContent = isDark ? '\u2600' : '\u263E';
        }
        globalThis.dispatchEvent(new CustomEvent('monkeysphere:themechanged', { detail: { theme } }));
    };
    globalThis.monkeysphereTheme = {
        current: () => document.documentElement.dataset.theme,
        set: theme => { SelfHostedAppearance.set(theme); return document.documentElement.dataset.theme; },
        toggle: () => SelfHostedAppearance.set(document.documentElement.dataset.theme === 'dark' ? 'light' : 'dark')
    };
    document.addEventListener('appearancechange', announce);
    document.addEventListener('DOMContentLoaded', announce);
    document.addEventListener('click', event => {
        if (event.target.closest('[data-theme-toggle]')) globalThis.monkeysphereTheme.toggle();
    });
})();
