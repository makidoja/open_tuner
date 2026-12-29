// Shows the on-air alerts, and brings the page back when one is clicked. It keeps and fetches nothing.
addEventListener('install',()=>skipWaiting());
addEventListener('activate',e=>e.waitUntil(clients.claim()));
addEventListener('notificationclick',e=>{e.notification.close();const u=e.notification.data||'./';
  e.waitUntil(clients.matchAll({type:'window',includeUncontrolled:true}).then(l=>l.length?l[0].focus():clients.openWindow(u)))});
