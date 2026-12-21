const bridge = window.chrome?.webview;
const pending = new Map();
const subscribers = new Set();

bridge?.addEventListener('message', ({ data }) => {
  if (data.event) {
    for (const subscriber of subscribers) subscriber(data.event, data.data);
    return;
  }
  const request = pending.get(data.id);
  if (!request) return;
  pending.delete(data.id);
  if (data.error) {
    const error = new Error(data.error);
    error.cancelled = Boolean(data.cancelled);
    request.reject(error);
  } else {
    request.resolve(data.result);
  }
});

export function call(command, data = {}) {
  if (!bridge) return Promise.reject(new Error('Open the installed HereSprint desktop app.'));
  return new Promise((resolve, reject) => {
    const id = crypto.randomUUID();
    pending.set(id, { resolve, reject });
    bridge.postMessage({ id, command, data });
  });
}

export function subscribe(handler) {
  subscribers.add(handler);
  return () => subscribers.delete(handler);
}

export function bytes(size = 0) {
  if (!size) return '0 MB';
  const gib = size / 1024 ** 3;
  return gib >= 1 ? new Intl.NumberFormat(undefined, { maximumFractionDigits: 1 }).format(gib) + ' GB'
    : Math.max(1, Math.round(size / 1024 ** 2)) + ' MB';
}

export const backendName = (name) => ({ cpu: 'CPU', cuda: 'CUDA', vulkan: 'Vulkan' })[name] || 'Automatic';
