// /ops: refresh from letters-web's JSON proxy (/data/ops) every 10 s. Mirrors the rules in Pages/Ops.cshtml(.cs).
import { formatTime } from './time.js';

const POLL_MS = 10000;
const REF = { lettersToday: 1000, waitingForElf: 50, inWorkshop: 80, capacity: 40 };
const root = document.getElementById('ops-live');
const healthEl = document.getElementById('ops-health');
let busy = false;

const nf = new Intl.NumberFormat('en-US');
const count = (n) => nf.format(n).replace(/,/g, ' ');
const pct = (v, ref) => (ref <= 0 ? 0 : Math.round(Math.min(1, Math.max(0, v / ref)) * 100));
const percent = (r) => `${(r * 100).toFixed(r >= 0.9995 ? 0 : 1)}%`;
const esc = (s) => String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const timeHtml = (iso, fmt = 'hm') => (iso ? `<time datetime="${esc(iso)}" data-fmt="${fmt}">${esc(formatTime(iso, fmt))}</time>` : '—');

function seconds(s) {
  s = Math.max(0, Math.floor(s));
  if (s < 60) return `${s} seconds`;
  if (s < 3600) { const m = Math.floor(s / 60), r = s % 60; return r === 0 ? `${m} min` : `${m} min ${String(r).padStart(2, '0')} s`; }
  return `${Math.floor(s / 3600)} h ${Math.floor((s % 3600) / 60)} min`;
}

const HEALTH = { healthy: 'Factory healthy', busy: 'Factory busy', degraded: 'Factory degraded' };

function boardStatus(r) {
  switch (r.status) {
    case 'boarding': return ['boarding', 'now'];
    case 'loading': case 'scheduled': return ['loading', ''];
    case 'grounded': return ['grounded', 'now'];
    case 'in_flight': return [r.expectedLandingAt ? `in flight · lands ${timeHtml(r.expectedLandingAt)}` : 'in flight', 'ok', true];
    case 'landed': {
      const delay = r.departedAt ? Math.round((new Date(r.departedAt) - new Date(r.scheduledAt)) / 60000) : 0;
      if (delay >= 1) return [`landed · ${delay} min late`, 'late'];
      if (delay <= -1 && r.gifts >= r.capacity) return ['landed · full, left early', 'ok'];
      return ['landed · on time', 'ok'];
    }
    default: return [String(r.status).replace(/_/g, ' '), ''];
  }
}

const giftsCell = (r) => (['loading', 'boarding', 'scheduled'].includes(r.status) ? (r.gifts > 0 ? `${r.gifts}/${r.capacity}` : '—') : String(r.gifts));

function boarding(deps) {
  const rank = (d) => (d.status === 'boarding' ? 0 : d.gifts > 0 ? 1 : 2);
  return deps.filter((d) => ['boarding', 'loading', 'scheduled'].includes(d.status))
    .sort((a, b) => rank(a) - rank(b) || new Date(a.scheduledAt) - new Date(b.scheduledAt))[0];
}

function progress(run, now) {
  if (!run.departedAt || !run.expectedLandingAt) return 50;
  const dep = new Date(run.departedAt), eta = new Date(run.expectedLandingAt);
  if (eta <= dep) return 50;
  const p = (now - dep) / (eta - dep);
  return Math.round(Math.min(0.97, Math.max(0.03, p)) * 1000) / 10;
}

const SLEIGH_SPRITE = '<g shape-rendering="crispEdges" transform="translate(-52,-14) scale(2.4)"><g fill="#5A3A1E"><rect x="0" y="7" width="2" height="2"/><rect x="2" y="6" width="5" height="3"/><rect x="3" y="9" width="1" height="3"/><rect x="6" y="9" width="1" height="3"/><rect x="2" y="3" width="1" height="3"/><rect x="0" y="3" width="2" height="1"/><rect x="10" y="7" width="2" height="2"/><rect x="12" y="6" width="5" height="3"/><rect x="13" y="9" width="1" height="3"/><rect x="16" y="9" width="1" height="3"/><rect x="12" y="3" width="1" height="3"/><rect x="10" y="3" width="2" height="1"/></g><rect x="17" y="8" width="8" height="1" fill="#F5C043"/><rect x="25" y="6" width="16" height="6" fill="#B3261E"/><rect x="41" y="4" width="2" height="8" fill="#B3261E"/><rect x="27" y="12" width="16" height="1" fill="#F5C043"/><rect x="28" y="2" width="4" height="4" fill="#1F5B3A"/><rect x="33" y="3" width="3" height="3" fill="#F5C043"/><rect x="37" y="2" width="4" height="4" fill="#7FB2FF"/><rect x="30" y="-1" width="3" height="3" fill="#F6D3B5"/><rect x="30" y="-2" width="3" height="1" fill="#B3261E"/></g>';
const SVG_NS = 'http://www.w3.org/2000/svg';

function renderScene(o) {
  const now = new Date(o.now);
  const deps = o.departures ?? [];
  const b = boarding(deps);
  const wl = root.querySelector('[data-workshop-label]');
  if (wl) wl.textContent = b ? `WORKSHOP · ${b.id} loading ${b.gifts}/${b.capacity}` : 'WORKSHOP';

  const flights = root.querySelector('[data-flights]');
  const flying = deps.filter((d) => d.status === 'in_flight').slice(0, 3);
  const keep = new Set(flying.map((f) => f.id));
  for (const g of [...flights.querySelectorAll('[data-run]')]) if (!keep.has(g.dataset.run)) g.remove();
  for (const run of flying) {
    let g = flights.querySelector(`[data-run="${CSS.escape(run.id)}"]`);
    if (!g) {
      g = document.createElementNS(SVG_NS, 'g');
      g.setAttribute('class', 'ride');
      g.dataset.run = run.id;
      g.innerHTML = `${SLEIGH_SPRITE}<text class="scene-label gold" y="-28"></text>`;
      g.style.offsetDistance = `${progress(run, now)}%`;
      flights.appendChild(g);
    }
    // next frame so a freshly added sleigh glides instead of jumping
    requestAnimationFrame(() => { g.style.offsetDistance = `${progress(run, now)}%`; });
    const label = g.querySelector('text');
    const lateLeg = progress(run, now) > 60;
    label.setAttribute('x', lateLeg ? '60' : '-40');
    label.setAttribute('text-anchor', lateLeg ? 'end' : 'start');
    label.textContent = `${run.id} · ${run.region} · ${run.gifts} gifts${run.expectedLandingAt ? ` · lands ${formatTime(run.expectedLandingAt)}` : ''}`;
  }
  const desc = root.querySelector('[data-scene-desc]');
  if (desc) desc.textContent = `${flying.length} sleighs in flight`;

  const ret = deps.filter((d) => d.status === 'landed' && d.landedAt && now - new Date(d.landedAt) < 30 * 60000)
    .sort((a, c) => new Date(c.landedAt) - new Date(a.landedAt))[0];
  const rg = root.querySelector('[data-returning]');
  if (rg) {
    rg.style.display = ret ? '' : 'none';
    if (ret) rg.querySelector('[data-returning-label]').textContent = `${ret.id} · returning empty · ${Math.max(0, Math.floor((now - new Date(ret.landedAt)) / 60000))} min ago`;
  }
  return b;
}

function setQ(key, text, width) {
  const n = root.querySelector(`[data-q="${key}"]`);
  const bar = root.querySelector(`[data-bar="${key}"]`);
  if (n) n.textContent = text;
  if (bar) bar.style.width = `${width}%`;
}

function render(o) {
  healthEl.dataset.health = o.health;
  healthEl.querySelector('[data-health-text]').textContent = HEALTH[o.health] ?? `Factory ${o.health}`;
  healthEl.querySelector('[data-now]').innerHTML = timeHtml(o.now, 'hms');

  const b = renderScene(o);
  const s = o.stages;
  setQ('lettersToday', count(o.lettersToday), pct(o.lettersToday, REF.lettersToday));
  setQ('waitingForElf', count(s.waitingForElf), pct(s.waitingForElf, REF.waitingForElf));
  setQ('inWorkshop', count(s.inWorkshop), pct(s.inWorkshop, REF.inWorkshop));
  setQ('onShelf', count(s.onShelf), pct(s.onShelf, b?.capacity > 0 ? b.capacity : REF.capacity));
  setQ('onTime', percent(o.onTimeRatio), pct(o.onTimeRatio, 1));

  const tbody = root.querySelector('[data-board]');
  const deps = o.departures ?? [];
  tbody.innerHTML = deps.length === 0
    ? '<tr><td colspan="6" class="dim">No sleighs on the board yet.</td></tr>'
    : deps.map((r) => {
      const [text, css, isHtml] = boardStatus(r);
      return `<tr><td>${esc(r.id)}</td><td>${esc(r.region)}</td><td>${esc(giftsCell(r))}</td><td>${timeHtml(r.scheduledAt)}</td><td>${timeHtml(r.departedAt)}</td><td class="${css}">${isHtml ? text : esc(text)}</td></tr>`;
    }).join('');

  const w = o.workshop;
  root.querySelector('[data-elves-text]').textContent = `${w.elvesBusy} of ${w.elfCount} busy`;
  const elves = root.querySelector('[data-elves]');
  const tiles = Math.min(32, Math.max(1, w.elfCount));
  if (elves.children.length !== tiles) elves.innerHTML = '<span></span>'.repeat(tiles);
  [...elves.children].forEach((el, i) => el.classList.toggle('busy', i < w.elvesBusy));
  elves.setAttribute('aria-label', `Elf agents: ${w.elvesBusy} busy, ${Math.max(0, w.elfCount - w.elvesBusy)} idle`);

  const f = (k, t) => { const el = root.querySelector(`[data-f="${k}"]`); if (el) el.textContent = t; };
  f('paint', `${seconds(w.paintSecondsAvg)} per gift (p95 ${seconds(w.paintSecondsP95)})`);
  f('budget', `${count(w.budgetUsed)} of ${count(w.budgetCap)} pictures painted`);
  f('retries', `${w.retriesLastHour} this hour${w.waitingBudgetLastHour > 0 ? ` · ${w.waitingBudgetLastHour} waiting for paint budget` : w.retriesLastHour > 0 ? ' (paint shop busy)' : ''}`);
  const shelf = Object.entries(o.shelfByRegion ?? {}).sort(([a], [c]) => a.localeCompare(c));
  f('shelf', shelf.length === 0 ? 'empty — every gift is on a sleigh' : shelf.map(([k, v]) => `${k} ${v}`).join(' · '));
}

async function tick() {
  if (document.hidden || busy) return;
  busy = true;
  const stale = root.querySelector('[data-stale]');
  try {
    const res = await fetch('/data/ops', { cache: 'no-store' });
    if (!res.ok) throw new Error(String(res.status));
    const data = await res.json();
    root.classList.add('settled');
    render(data);
    root.dataset.hasData = '1';
    if (stale) stale.hidden = true;
    document.querySelector('.notice[role="status"]')?.remove();
  } catch {
    if (stale && root.dataset.hasData === '1') stale.hidden = false;
    healthEl.dataset.health = root.dataset.hasData === '1' ? healthEl.dataset.health : 'offline';
  } finally {
    busy = false;
  }
}

if (root && healthEl) {
  setInterval(tick, POLL_MS);
  document.addEventListener('visibilitychange', () => { if (!document.hidden) tick(); });
}
