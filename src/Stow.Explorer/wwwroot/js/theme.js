// Applies the remembered theme before first paint (spec 007-0 R3.2). The theme signal is persisted by the agent at
// localStorage["vx:theme"]; this runs as the first thing inside <body> so there is no flash.
(function () {
    try {
        var raw = localStorage.getItem('vx:theme');
        var theme = raw ? JSON.parse(raw) : null;
        if (theme === 'dark' || theme === 'light') {
            document.body.setAttribute('data-theme', theme);
        }
    } catch (e) { /* storage unavailable: the system preference applies */ }
})();
