// Strictly passive observer for PoE 2 trade fetch responses on the user's open tab.
// Sends nothing to the trade site and clicks nothing.
(() => {
  if (window.__gh2TradeAlertsHook) return;
  window.__gh2TradeAlertsHook = true;

  const isFetch = url => /\/api\/trade2?\/fetch\//.test(String(url));

  function parseListings(body) {
    try {
      const data = JSON.parse(body);
      if (!data || !Array.isArray(data.result)) return [];
      const out = [];
      for (const entry of data.result) {
        if (!entry || typeof entry.id !== 'string') continue;
        const item = entry.item || {};
        const listing = entry.listing || {};
        const price = listing.price || {};
        const account = listing.account || {};
        const name = [item.name, item.typeLine].filter(s => typeof s === 'string' && s.trim().length > 0).join(' ').trim();
        out.push({
          id: entry.id,
          item: (name || item.baseType || 'Item').slice(0, 200),
          amount: typeof price.amount === 'number' && isFinite(price.amount) ? price.amount : null,
          currency: typeof price.currency === 'string' ? price.currency : '',
          seller: String(account.lastCharacterName || account.name || '').slice(0, 80)
        });
      }
      return out;
    } catch {
      return [];
    }
  }

  function emit(body) {
    const items = parseListings(body);
    if (items.length > 0) {
      window.postMessage({ source: 'gh2-trade-alerts', items }, location.origin);
    }
  }

  const origOpen = XMLHttpRequest.prototype.open;
  XMLHttpRequest.prototype.open = function (_method, url) {
    this.__gh2Url = String(url);
    return origOpen.apply(this, arguments);
  };

  const origSend = XMLHttpRequest.prototype.send;
  XMLHttpRequest.prototype.send = function () {
    if (this.__gh2Url && isFetch(this.__gh2Url)) {
      this.addEventListener('load', () => {
        try {
          if (this.status === 200) {
            const text = this.responseType === '' || this.responseType === 'text' ? this.responseText : JSON.stringify(this.response);
            emit(text);
          }
        } catch {
          // Never interfere with the trade page.
        }
      });
    }
    return origSend.apply(this, arguments);
  };

  const origFetch = window.fetch;
  window.fetch = function (input) {
    const url = typeof input === 'string' ? input : (input && input.url) || '';
    const result = origFetch.apply(this, arguments);
    if (isFetch(url)) {
      result
        .then(r => (r.status === 200 ? r.clone().text().then(emit) : null))
        .catch(() => {});
    }
    return result;
  };
})();
