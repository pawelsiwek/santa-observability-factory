// Sleigh cam on /track/{id} while the letter is in flight: a looping clip from the sleigh's front rail, the child's gift
// composited into the sack (bottom-left), and a HUD fed by the real flight data (departure, ETA, sleigh id, region).
//
// Clips live in wwwroot/video as <name>.mp4 + <name>.webp (poster). Add a variant to a region below and the page picks one
// at random per visit. `gift` is where the sack mouth sits in that clip: left/bottom/width in % of the frame, tilt in deg.
const CAMS = {
  'EU-North': [
    { src: 'sleigh-cam-eu-north', gift: { x: 4, y: 13, w: 12.5, rot: -7 } },
  ],
  'EU-West': [
    { src: 'sleigh-cam-eu-west', gift: { x: 4, y: 13, w: 13, rot: -6 } },
  ],
  'Americas': [
    { src: 'sleigh-cam-americas', gift: { x: 3.5, y: 13, w: 12, rot: -8 } },
  ],
};

const reduced = matchMedia('(prefers-reduced-motion: reduce)');
let hudTimer;

function pad(n) { return String(Math.max(0, Math.floor(n))).padStart(2, '0'); }
function hms(sec) { return `${pad(sec / 3600)}:${pad((sec % 3600) / 60)}:${pad(sec % 60)}`; }
function ms(sec) { return `${pad(sec / 60)}:${pad(sec % 60)}`; }

function pick(region) {
  const list = CAMS[region] ?? CAMS['EU-North'];
  return list[Math.floor(Math.random() * list.length)];
}

/** Wire the sleigh cam inside `root` (the #track-live fragment). Safe to call again after the fragment is replaced. */
export function mountSleighCam(root) {
  clearInterval(hudTimer);
  const cam = root?.querySelector('[data-cam]');
  if (!cam) return;

  const video = cam.querySelector('video');
  const variant = pick(cam.dataset.region);
  const media = cam.dataset.media || '/video'; // Blob on Azure (MEDIA_BASE_URL), wwwroot locally
  if (video && video.dataset.src !== variant.src) {
    video.dataset.src = variant.src;
    video.poster = `${media}/${variant.src}.webp`;
    video.innerHTML = '';
    const s = document.createElement('source');
    s.src = `${media}/${variant.src}.mp4`;
    s.type = 'video/mp4';
    video.appendChild(s);
    video.load();
  }
  const g = variant.gift;
  cam.style.setProperty('--gift-x', `${g.x}%`);
  cam.style.setProperty('--gift-y', `${g.y}%`);
  cam.style.setProperty('--gift-w', `${g.w}%`);
  cam.style.setProperty('--gift-rot', `${g.rot}deg`);

  const shipped = new Date(cam.dataset.shipped).getTime();
  const eta = new Date(cam.dataset.eta).getTime();
  const flight = Math.max(60_000, eta - shipped);

  // Everyone watching sees the same moment of the clip: offset by the time already flown.
  function sync() {
    if (reduced.matches || !Number.isFinite(video.duration) || video.duration === 0) return;
    const t = ((Date.now() - shipped) / 1000) % video.duration;
    if (Math.abs(video.currentTime - t) > 1.5) video.currentTime = t;
  }
  if (video) {
    if (reduced.matches) {
      video.removeAttribute('autoplay');
      video.pause();
    } else {
      video.addEventListener('loadedmetadata', sync, { once: true });
      if (video.readyState >= 1) sync();
      video.play().catch(() => { /* autoplay blocked: the poster stays, the HUD still runs */ });
      // The loop restart reads as a dropped frame on a real link — lean into it.
      let last = 0;
      video.addEventListener('timeupdate', () => {
        if (video.currentTime < 0.35 && last > video.duration - 0.6) {
          cam.classList.add('glitch');
          setTimeout(() => cam.classList.remove('glitch'), 260);
        }
        last = video.currentTime;
      });
    }
  }

  const tc = cam.querySelector('[data-tc]');
  const etaEl = cam.querySelector('[data-eta-left]');
  const altEl = cam.querySelector('[data-alt]');
  const spdEl = cam.querySelector('[data-spd]');
  function hud() {
    const now = Date.now();
    const elapsed = (now - shipped) / 1000;
    const left = (eta - now) / 1000;
    const progress = Math.min(1, Math.max(0, (now - shipped) / flight));
    if (tc) tc.textContent = hms(elapsed);
    if (left <= 0) {
      cam.classList.add('landing');
      if (etaEl) etaEl.textContent = 'LANDING';
    } else if (etaEl) {
      etaEl.textContent = `ETA ${ms(left)}`;
      if (left < 45) cam.classList.add('final'); // last seconds: the HUD leans forward
    }
    // Pretend flight profile: climb, cruise, descend. Pure decoration — the real numbers are the timestamps.
    const arc = Math.sin(Math.PI * progress);
    const wobble = Math.sin(elapsed / 3.7) * 18 + Math.sin(elapsed / 1.3) * 6;
    if (altEl) altEl.textContent = `ALT ${Math.round(140 + 2460 * arc + wobble).toLocaleString('en-US')} ft`;
    if (spdEl) spdEl.textContent = `${Math.round(38 + 94 * Math.pow(arc, 0.6) + wobble / 4)} kn`;
  }
  hud();
  hudTimer = setInterval(hud, 1000);
}
