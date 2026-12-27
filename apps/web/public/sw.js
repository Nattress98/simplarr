const CACHE_VERSION = 'signal-shell-v1'
const APP_SHELL = [
  '/',
  '/index.html',
  '/manifest.webmanifest',
  '/favicon.svg',
  '/icons/icon-192.png',
  '/icons/icon-512.png',
  '/icons/apple-touch-icon.png',
]

self.addEventListener('install', event => {
  event.waitUntil(
    caches.open(CACHE_VERSION)
      .then(cache => cache.addAll(APP_SHELL))
      .then(() => self.skipWaiting()),
  )
})

self.addEventListener('activate', event => {
  event.waitUntil(
    caches.keys()
      .then(keys => Promise.all(keys.filter(key => key !== CACHE_VERSION).map(key => caches.delete(key))))
      .then(() => self.clients.claim()),
  )
})

self.addEventListener('push', event => {
  if (!event.data) return
  let payload = {}
  try { payload = event.data.json() } catch { payload = { message: event.data.text() } }
  event.waitUntil(self.registration.showNotification(payload.title || 'Signal', {
    body: payload.message ?? '',
    tag: payload.tag,
    data: { url: payload.url || '/' },
  }))
})

self.addEventListener('notificationclick', event => {
  event.notification.close()
  const url = event.notification.data?.url || '/'
  event.waitUntil((async () => {
    const clientList = await self.clients.matchAll({ type: 'window', includeUncontrolled: true })
    for (const client of clientList) {
      try {
        await client.focus()
        if ('navigate' in client) await client.navigate(url)
        return
      } catch { /* client may already be gone */ }
    }
    await self.clients.openWindow(url)
  })())
})

self.addEventListener('fetch', event => {
  const { request } = event
  if (request.method !== 'GET') return

  const url = new URL(request.url)
  // The Vite dev server serves live source modules; caching them would pin
  // stale code across edits, so skip the cache entirely there.
  if (self.location.port === '5173') return
  // Never cache API responses or credentials-bearing requests.
  if (url.origin !== self.location.origin || url.pathname.startsWith('/api/')) return

  if (request.mode === 'navigate') {
    event.respondWith(
      fetch(request)
        .then(response => {
          if (response.ok) {
            const copy = response.clone()
            void caches.open(CACHE_VERSION).then(cache => cache.put(request, copy))
          }
          return response
        })
        .catch(async () => {
          const cached = await caches.match(request)
          return cached || await caches.match('/index.html') || await caches.match('/')
        }),
    )
    return
  }

  const cacheable = ['script', 'style', 'image', 'font']
  if (!cacheable.includes(request.destination) && !url.pathname.endsWith('.webmanifest')) return

  event.respondWith(
    caches.match(request).then(cached => cached || fetch(request).then(response => {
      if (response.ok) {
        const copy = response.clone()
        void caches.open(CACHE_VERSION).then(cache => cache.put(request, copy))
      }
      return response
    })),
  )
})
