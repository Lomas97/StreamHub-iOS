if (window.isSecureContext && 'serviceWorker' in navigator && window.top === window)
    window.addEventListener('load', () => {
        navigator.serviceWorker.register('/sw.js').catch(() => {});
    }, { once: true });
