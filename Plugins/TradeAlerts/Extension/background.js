// Localhost-only WebSocket relay for GameHelper2 TradeAlerts (127.0.0.1:12345-12349).
const PORTS = [12345, 12346, 12347, 12348, 12349];
let socket = null;
let portIndex = 0;
let retryTimer = null;

function connect() {
  if (socket && (socket.readyState === WebSocket.OPEN || socket.readyState === WebSocket.CONNECTING)) {
    return;
  }

  const port = PORTS[portIndex % PORTS.length];
  let ws;
  try {
    ws = new WebSocket(`ws://127.0.0.1:${port}/bridge/`);
  } catch {
    scheduleRetry();
    return;
  }

  socket = ws;
  ws.onopen = () => {
    try {
      ws.send(JSON.stringify({ type: 'hello', version: 1 }));
    } catch {
      // Ignore send error.
    }
  };
  ws.onclose = () => {
    if (socket === ws) {
      socket = null;
      portIndex = (portIndex + 1) % PORTS.length;
      scheduleRetry();
    }
  };
  ws.onerror = () => {};
}

function scheduleRetry() {
  if (retryTimer !== null) return;
  retryTimer = setTimeout(() => {
    retryTimer = null;
    connect();
  }, 5000);
}

chrome.runtime.onMessage.addListener(message => {
  if (!message || message.type !== 'listings' || !Array.isArray(message.items)) return;
  if (!socket || socket.readyState !== WebSocket.OPEN) {
    connect();
    return;
  }
  try {
    socket.send(JSON.stringify({ type: 'listings', items: message.items, age: 0 }));
  } catch {
    // Ignore transient disconnect.
  }
});

connect();
