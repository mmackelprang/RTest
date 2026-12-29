// Start-up and reconnection for the phone remote (/remote only; the console's pages use App.razor's own script).
//
// A phone's screen goes off every few minutes and takes the connection with it, often without either end
// noticing. So when the page is looked at again, it is checked at once rather than left to a timeout: a tap
// must not vanish into a connection that only looks alive.
(function () {
  const ANSWER_LIMIT_MS = 1000;
  const LATE_MS = 250;
  const SPARE_CONNECTIONS = 6;
  const FAST_RETRIES = 20;
  const SWIPE_PX = 80;

  let page = null;
  let reloading = false;
  let checking = false;
  let answering = null;

  const overlay = () => document.getElementById('components-reconnect-modal');
  const isLost = () => overlay().classList.contains('components-reconnect-show');
  const wait = ms => new Promise(resolve => setTimeout(resolve, ms));

  // Resolves once the console answers. A browser keeps up to six connections to a server open for reuse, and
  // after a sleep every one of them can be dead: tried one at a time, each costs a full timeout. So all six are
  // tried together, and a request that is cancelled takes its dead connection with it.
  function consoleAnswers() {
    return answering ??= tryTogether().finally(() => { answering = null; });
  }

  async function tryTogether() {
    for (let limit = 500; ; limit = 2000) {
      const answers = await Promise.all(Array.from({ length: SPARE_CONNECTIONS }, (_, i) =>
        fetch('/api/health/version?wake=' + i, { cache: 'no-store', signal: AbortSignal.timeout(limit) })
          .then(answer => answer.ok, () => false)));
      if (answers.includes(true)) return;
      if (limit > 500) await wait(500);
    }
  }

  // Waits for the console first: reloading while it can't be reached would leave the browser's own error page
  // up, which never comes back by itself.
  async function reload() {
    if (reloading) return;
    reloading = true;
    overlay().classList.add('rm-lost-now');
    await consoleAnswers();
    location.reload();
  }

  async function check() {
    if (reloading || checking) return;
    checking = true;
    try {
      if (isLost()) {
        // Taking up the old connection keeps the page as it was. If that isn't quick, a fresh page is.
        await consoleAnswers();
        const resumed = isLost() ? await Promise.race([Blazor.reconnect(), wait(ANSWER_LIMIT_MS)]) : true;
        if (resumed !== true && isLost()) await reload();
      } else if (page) {
        const ping = page.invokeMethodAsync('Ping');
        // A late answer is probably none at all: start clearing the way for the reload that would follow.
        if (await Promise.race([ping, wait(LATE_MS)]) !== true) consoleAnswers();
        const answered = await Promise.race([ping, wait(ANSWER_LIMIT_MS - LATE_MS)]);
        if (answered !== true) await reload();
      }
    } catch {
      await reload();
    } finally {
      checking = false;
    }
  }

  // Shown by the browser itself, which also closes it on Escape and the phone's Back button. A tap outside or a
  // swipe down is added here.
  function openSheet(sheet) {
    if (!sheet.dataset.ready) {
      sheet.dataset.ready = 'true';
      let from = null;
      sheet.addEventListener('click', e => { if (e.target === sheet) sheet.close(); });
      sheet.addEventListener('touchstart', e => { from = sheet.scrollTop <= 0 ? e.touches[0].clientY : null; }, { passive: true });
      sheet.addEventListener('touchmove', e => {
        const down = from === null ? 0 : e.touches[0].clientY - from;
        sheet.style.translate = down > 0 ? '0 ' + down + 'px' : '';
      }, { passive: true });
      const end = e => {
        const down = from === null || !e.changedTouches.length ? 0 : e.changedTouches[0].clientY - from;
        from = null;
        sheet.style.translate = '';
        if (e.type === 'touchend' && down > SWIPE_PX) sheet.close();
      };
      sheet.addEventListener('touchend', end);
      sheet.addEventListener('touchcancel', end);
    }
    if (!sheet.open) sheet.showModal();
  }

  // The phone's Back button takes one entry off the browser's history. So the page keeps one entry there for each
  // place it has gone into, and hears of it when one is taken. A move the page itself asks for is not reported.
  let depth = history.state?.rm ?? 0;
  let moved = null;
  let moves = Promise.resolve();

  async function moveTo(wanted) {
    while (depth < wanted) history.pushState({ ...history.state, rm: ++depth }, '');
    if (depth > wanted) {
      const arrived = new Promise(resolve => { moved = resolve; });
      const by = wanted - depth;
      depth = wanted;
      history.go(by);
      await Promise.race([arrived, wait(500)]);
      moved = null;
    }
  }

  window.addEventListener('popstate', function (e) {
    if (moved) return moved();
    const now = e.state?.rm ?? 0;
    if (now > depth) history.go(depth - now); // the browser's Forward: there is nothing to go forward to
    for (; depth > now; depth--) page?.invokeMethodAsync('Back');
  });

  window.radioRemote = {
    register: function (reference) { page = reference; this.setDepth(0); },
    setDepth: function (wanted) { moves = moves.then(() => moveTo(wanted)); },
    openSheet: openSheet,
    closeSheet: function (sheet) { if (sheet.open) sheet.close(); },
    getPreference: function (key) { try { return localStorage.getItem('remote-' + key); } catch { return null; } },
    setPreference: function (key, value) { try { localStorage.setItem('remote-' + key, value); } catch { /* private tab */ } }
  };

  document.addEventListener('visibilitychange', function () {
    if (document.visibilityState === 'visible') check();
  });
  window.addEventListener('online', check);

  // An open sheet is above everything else on the page, so the message has to join it up there.
  function showLost() {
    const lost = overlay();
    const wanted = ['show', 'failed', 'rejected'].some(s => lost.classList.contains('components-reconnect-' + s)) || lost.classList.contains('rm-lost-now');
    if (wanted !== lost.matches(':popover-open')) lost.togglePopover(wanted);
  }

  // Refused (the console restarted, or was away too long) and given up both need a fresh page.
  new MutationObserver(function () {
    showLost();
    const classes = overlay().classList;
    if (classes.contains('components-reconnect-rejected') || classes.contains('components-reconnect-failed')) reload();
  }).observe(overlay(), { attributes: true, attributeFilter: ['class'] });

  Blazor.start({
    circuit: {
      reconnectionOptions: {
        maxRetries: 1000000,
        retryIntervalMilliseconds: attempts => attempts < FAST_RETRIES ? 500 : 2000
      },
      configureSignalR: function (builder) {
        builder.withServerTimeout(120000);
        builder.withKeepAliveInterval(30000);
      }
    }
  }).catch(reload);
})();
