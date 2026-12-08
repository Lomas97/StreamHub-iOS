(() => {
    const Recognition = window.SpeechRecognition ?? window.webkitSpeechRecognition;
    if (!Recognition) return;

    const enable = () => document.querySelectorAll('[data-voice-search][hidden]')
        .forEach(button => { button.hidden = false; });
    enable();
    new MutationObserver(enable).observe(document.body, { childList: true, subtree: true });

    document.addEventListener('click', event => {
        const button = event.target.closest?.('[data-voice-search]');
        if (!button || button.disabled) return;
        const search = button.closest('.header-search');
        const input = search?.querySelector('input[type="search"]');
        const status = search?.querySelector('[data-voice-status]');
        if (!input || !status) return;
        const recognition = new Recognition();
        recognition.lang = document.documentElement.lang || 'es';
        recognition.interimResults = false;
        button.disabled = true;
        status.textContent = 'Escuchando.';
        recognition.onresult = result => {
            if (!input.isConnected) return;
            input.value = result.results[0]?.[0]?.transcript?.trim().slice(0, 100) ?? '';
            input.dispatchEvent(new Event('input', { bubbles: true }));
            input.focus();
            status.textContent = 'Texto dictado.';
        };
        recognition.onerror = () => { status.textContent = 'No se pudo usar el micrófono.'; };
        recognition.onend = () => { button.disabled = false; };
        try { recognition.start(); }
        catch { button.disabled = false; status.textContent = 'No se pudo iniciar el dictado.'; }
    });
})();
