(() => {
  window.addEventListener('message', event => {
    if (event.source !== window || event.origin !== location.origin) return;
    const data = event.data;
    if (!data || data.source !== 'gh2-trade-alerts' || !Array.isArray(data.items)) return;
    try {
      chrome.runtime.sendMessage({ type: 'listings', items: data.items });
    } catch {
      // Extension reloaded; ignore stale tab.
    }
  });
})();
