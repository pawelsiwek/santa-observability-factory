// Letter form: live character counter + a gentle "sending…" state. Validation is server-side.
const form = document.getElementById('letter-form');
if (form) {
  const area = form.querySelector('textarea');
  const out = form.querySelector('[data-count]');
  const counter = form.querySelector('.counter');
  const max = Number(area?.getAttribute('maxlength')) || 1000;
  const update = () => {
    const n = area.value.length;
    out.textContent = String(n);
    counter.classList.toggle('near', n > max * 0.9);
  };
  if (area && out) {
    area.addEventListener('input', update);
    update();
  }
  form.addEventListener('submit', () => {
    const btn = form.querySelector('button[type="submit"]');
    if (btn) {
      // Disable after the browser has captured the submission so the button value is not lost.
      setTimeout(() => { btn.disabled = true; }, 0);
      btn.firstChild.textContent = 'Sending to the North Pole… ';
    }
  });
}

// Coming back with the browser's back button: make the button usable again.
window.addEventListener('pageshow', () => {
  const btn = document.querySelector('#letter-form button[type="submit"]');
  if (btn) { btn.disabled = false; btn.firstChild.textContent = 'Send to the North Pole '; }
});
