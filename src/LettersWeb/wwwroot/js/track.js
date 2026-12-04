// /track/{id}: poll letters-web's own JSON proxy every 5 s; when the letter moves on, swap in the freshly rendered timeline.
import { localizeTimes, watchGiftImages } from './time.js';
import { mountSleighCam } from './sleigh-cam.js';

const POLL_MS = 5000;
let live = document.getElementById('track-live');
let timer;
let busy = false;

function sigOf(letter) {
  // Status, event count, and the loading sleigh's state/slot (boarding, rescheduled) — anything that changes the rendered text.
  const d = letter.nextDeparture;
  const slot = d ? new Date(d.scheduledAt).toISOString().slice(11, 16).replace(':', '') : '';
  return `${letter.status}|${(letter.events ?? []).length}|${d?.status ?? ''}|${slot}`;
}

function setStale(on) {
  const el = live?.querySelector('[data-stale]');
  if (el) el.hidden = !on;
}

function updateCountdown() {
  const badge = live?.querySelector('[data-badge]');
  if (!badge) return;
  const onTime = badge.dataset.ontime === '1' ? 'On time' : 'Running late';
  if (badge.dataset.eta) {            // in flight: count down to landing
    const mins = Math.max(0, Math.ceil((new Date(badge.dataset.eta).getTime() - Date.now()) / 60000));
    badge.textContent = `${onTime} · ${mins <= 0 ? 'landing now' : `lands in ${mins} min`}`;
  } else if (badge.dataset.depart) {  // on the shelf: count down to the scheduled take-off
    const mins = Math.max(0, Math.ceil((new Date(badge.dataset.depart).getTime() - Date.now()) / 60000));
    badge.textContent = `${onTime} · ${mins <= 0 ? 'take-off any moment' : `take-off in ${mins} min`}`;
  }
}

async function refreshFragment() {
  const res = await fetch(location.pathname, { headers: { Accept: 'text/html' }, cache: 'no-store' });
  if (!res.ok) return false;
  const doc = new DOMParser().parseFromString(await res.text(), 'text/html');
  const next = doc.getElementById('track-live');
  if (!next) return false;
  next.classList.add('settled');
  live.replaceWith(next);
  live = next;
  localizeTimes(live);
  watchGiftImages(live);
  mountSleighCam(live);
  const title = doc.querySelector('title');
  if (title) document.title = title.textContent;
  return true;
}

async function tick() {
  if (!live) return;
  if (document.hidden || busy) { schedule(); return; }
  busy = true;
  try {
    const res = await fetch(`/data/letters/${encodeURIComponent(live.dataset.id)}`, { cache: 'no-store' });
    if (res.status === 404) { live = null; return; } // gone (purged) — stop quietly
    if (!res.ok) throw new Error(String(res.status));
    const letter = await res.json();
    setStale(false);
    if (sigOf(letter) !== live.dataset.sig) await refreshFragment();
    if (letter.status === 'delivered') { live = null; return; } // the end of the journey: stop polling
  } catch {
    setStale(true);
  } finally {
    busy = false;
  }
  updateCountdown();
  schedule();
}

function schedule() {
  clearTimeout(timer);
  timer = setTimeout(tick, POLL_MS);
}

if (live) {
  updateCountdown();
  mountSleighCam(live);
  schedule();
  document.addEventListener('visibilitychange', () => { if (!document.hidden) tick(); });
}
