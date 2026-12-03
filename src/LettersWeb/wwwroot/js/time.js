// Server renders <time datetime="…Z" data-fmt="hm|hms"> in UTC; show it in the visitor's own time zone.
const fmts = {
  hm: new Intl.DateTimeFormat(undefined, { hour: '2-digit', minute: '2-digit', hour12: false }),
  hms: new Intl.DateTimeFormat(undefined, { hour: '2-digit', minute: '2-digit', second: '2-digit', hour12: false }),
};

export function formatTime(iso, fmt = 'hm') {
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? '—' : (fmts[fmt] ?? fmts.hm).format(d);
}

export function localizeTimes(root = document) {
  for (const el of root.querySelectorAll('time[datetime][data-fmt]')) {
    el.textContent = formatTime(el.getAttribute('datetime'), el.dataset.fmt);
  }
  // SVG cannot hold <time>: <tspan data-datetime="…">
  for (const el of root.querySelectorAll('[data-datetime][data-fmt]')) {
    el.textContent = formatTime(el.dataset.datetime, el.dataset.fmt);
  }
}

// Gift pictures that fail to load (blob not there yet, offline) fall back to a painted sample on the green backdrop.
const pool = ['bicycle', 'dragon-books', 'headphones', 'ps5', 'raccoon', 'robot-dino', 'skates'];
function fallback(img) {
  if (img.dataset.fallback) return;
  img.dataset.fallback = '1';
  let h = 0;
  for (const c of img.currentSrc || img.src) h = (h * 31 + c.charCodeAt(0)) >>> 0;
  img.src = `/img/gift-${pool[h % pool.length]}.webp`;
}
export function watchGiftImages(root = document) {
  for (const img of root.querySelectorAll('img.gift-img')) {
    if (img.complete && img.naturalWidth === 0) fallback(img);
  }
}
document.addEventListener('error', (e) => {
  const t = e.target;
  if (t instanceof HTMLImageElement && t.classList.contains('gift-img')) fallback(t);
}, true);

localizeTimes();
watchGiftImages();
