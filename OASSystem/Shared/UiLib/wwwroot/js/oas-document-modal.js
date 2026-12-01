// Use the native top layer for clipping, keyboard focus and inert background.
const handlers = new WeakMap();
export function open(dialog, callback) {
    if (!dialog || !dialog.isConnected || dialog.open) return;
    const cancel = event => {
        event.preventDefault();
        callback.invokeMethodAsync('CancelFromBrowser').catch(() => {});
    };
    handlers.set(dialog, cancel);
    dialog.addEventListener('cancel', cancel);
    dialog.showModal();
}
export function release(dialog) {
    if (!dialog) return;
    const cancel = handlers.get(dialog);
    if (cancel) dialog.removeEventListener('cancel', cancel);
    handlers.delete(dialog);
    if (dialog.open) dialog.close();
}
