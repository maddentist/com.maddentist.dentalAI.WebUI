// Kill-switch service worker: removes any previously registered Blazor template
// service worker so Edge never stalls subresource requests in Pending.
self.addEventListener('install', () => self.skipWaiting());
self.addEventListener('activate', event => {
    event.waitUntil(self.registration.unregister());
});
