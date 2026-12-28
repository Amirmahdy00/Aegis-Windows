// WebView2 bridge helper (gracefully falls back to standalone browser preview)
const hasWebView = !!(window.chrome && window.chrome.webview);

function sendHost(type, payload) {
  if (!hasWebView) return false;
  try {
    window.chrome.webview.postMessage({ type, ...(payload || {}) });
    return true;
  } catch (err) {
    notify(`Bridge error: ${err.message}`, 'error');
    return false;
  }
}

function escapeHtml(value) {
  return String(value ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

// Toast feedback
let toastTimer;
function notify(msg, level = 'info') {
  const toast = document.getElementById('toast');
  if (!toast) return;
  toast.textContent = msg;
  toast.classList.remove('border-primary', 'border-warning', 'border-error', 'text-on-surface');
  if (level === 'error') {
    toast.classList.add('border-error', 'text-on-surface');
  } else if (level === 'warning') {
    toast.classList.add('border-warning', 'text-on-surface');
  } else {
    toast.classList.add('border-primary', 'text-on-surface');
  }
  toast.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { toast.hidden = true; }, 2800);
}

// Unified Tab Router
const tabOrder = ['dashboard', 'targets', 'schedule', 'settings'];
function switchTab(name) {
  if (!tabOrder.includes(name)) return;
  tabOrder.forEach(t => {
    const btn = document.getElementById(`tab-${t}`);
    const panel = document.getElementById(`panel-${t}`);
    if (!btn || !panel) return;
    const pill = btn.querySelector('.tab-active-pill');
    const isActive = t === name;

    btn.setAttribute('aria-selected', isActive ? 'true' : 'false');
    btn.tabIndex = isActive ? 0 : -1;
    btn.classList.toggle('text-on-primary-deep', isActive);
    btn.classList.toggle('text-on-surface-variant', !isActive);
    btn.classList.toggle('hover:bg-surface-container-high', !isActive);
    btn.classList.toggle('hover:text-on-surface', !isActive);
    if (pill) pill.classList.toggle('hidden', !isActive);

    if (isActive) {
      btn.classList.remove('is-animating');
      void btn.offsetWidth;
      btn.classList.add('is-animating');

      panel.hidden = false;
      panel.classList.remove('tab-panel-enter');
      void panel.offsetWidth;
      panel.classList.add('tab-panel-enter');
    } else {
      panel.hidden = true;
      btn.classList.remove('is-animating');
    }
  });

  if (hasWebView) {
    if (name === 'dashboard') {
      sendHost('state.refresh');
    } else if (name === 'targets') {
      sendHost('targets.list');
      requestDiscover();
    } else if (name === 'schedule') {
      sendHost('schedule.list');
    } else if (name === 'settings') {
      sendHost('settings.get');
      sendHost('pending.list');
      sendHost('diagnostics.check');
    }
  }
}

tabOrder.forEach(t => {
  const btn = document.getElementById(`tab-${t}`);
  if (btn) btn.addEventListener('click', () => switchTab(t));
});

const quickNavTargets = document.getElementById('quickNavTargets');
if (quickNavTargets) {
  quickNavTargets.addEventListener('click', () => switchTab('targets'));
  quickNavTargets.addEventListener('keydown', (e) => {
    if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); switchTab('targets'); }
  });
}

const quickNavSchedule = document.getElementById('quickNavSchedule');
if (quickNavSchedule) {
  quickNavSchedule.addEventListener('click', () => switchTab('schedule'));
  quickNavSchedule.addEventListener('keydown', (e) => {
    if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); switchTab('schedule'); }
  });
}

// Dashboard refs
const heroCard = document.getElementById('heroCard');
const pauseBtn = document.getElementById('pauseBtn');
const pauseBtnText = document.getElementById('pauseBtnText');
const refreshStatusBtn = document.getElementById('refreshStatusBtn');
const runSingleCheckBtn = document.getElementById('runSingleCheckBtn');
const toggleLogsBtn = document.getElementById('toggleLogsBtn');
const toggleLogsBtnText = document.getElementById('toggleLogsBtnText');
const sessionLogsCard = document.getElementById('sessionLogsCard');
const sessionLogsOutput = document.getElementById('sessionLogsOutput');
const copyLogsBtn = document.getElementById('copyLogsBtn');
const clearLogsBtn = document.getElementById('clearLogsBtn');
const shieldActive = document.getElementById('shieldActiveIcon');
const shieldStopped = document.getElementById('shieldStoppedIcon');
const heroTitle = document.getElementById('heroTitle');
const heroDesc = document.getElementById('heroDesc');
const heroStatusPill = document.getElementById('heroStatusPill');
const heroStatusDot = document.getElementById('heroStatusDot');
const heroStatusText = document.getElementById('heroStatusText');
const headerStatusPill = document.getElementById('headerStatusPill');
const headerStatusDot = document.getElementById('headerStatusDot');
const headerStatusText = document.getElementById('headerStatusText');
const statLoopValue = document.getElementById('statLoopValue');
const statLoopNote = document.getElementById('statLoopNote');
const statTargetsValue = document.getElementById('statTargetsValue');
const statCaptureValue = document.getElementById('statCaptureValue');
const statCaptureNote = document.getElementById('statCaptureNote');
const statModelValue = document.getElementById('statModelValue');
const statModelNote = document.getElementById('statModelNote');
const healthScheduleState = document.getElementById('healthScheduleState');
const healthActiveWindow = document.getElementById('healthActiveWindow');
const healthCaptureAdapter = document.getElementById('healthCaptureAdapter');
const healthDesktopFallback = document.getElementById('healthDesktopFallback');
const healthWindowsCount = document.getElementById('healthWindowsCount');
const healthTimeZone = document.getElementById('healthTimeZone');
const quickTargetsSubtitle = document.getElementById('quickTargetsSubtitle');
const quickScheduleSubtitle = document.getElementById('quickScheduleSubtitle');
const footerDot = document.getElementById('footerDot');
const footerStatus = document.getElementById('footerStatus');
const footerLastRefresh = document.getElementById('footerLastRefresh');
const timedLockCard = document.getElementById('timedLockCard');
const timedLockLabel = document.getElementById('timedLockLabel');
const lockProgressFill = document.getElementById('lockProgressFill');
const lockProgressText = document.getElementById('lockProgressText');

let isPaused = true;
let lastTickCount = 0;
let lastHealthOverall = 'Healthy';
const sessionLogEntries = [];

function appendLogEntry(entry) {
  if (!entry) return;
  sessionLogEntries.unshift(String(entry));
  if (sessionLogEntries.length > 100) sessionLogEntries.length = 100;
  if (sessionLogsCard && !sessionLogsCard.hidden && sessionLogsOutput) {
    sessionLogsOutput.textContent = sessionLogEntries.join('\n────────────────────────────────────────\n');
  }
}

if (toggleLogsBtn && sessionLogsCard) {
  toggleLogsBtn.addEventListener('click', () => {
    const show = sessionLogsCard.hidden;
    sessionLogsCard.hidden = !show;
    if (toggleLogsBtnText) toggleLogsBtnText.textContent = show ? 'Hide Logs' : 'Show Logs';
    if (show && sessionLogsOutput) {
      sessionLogsOutput.textContent = sessionLogEntries.length > 0
        ? sessionLogEntries.join('\n────────────────────────────────────────\n')
        : 'No monitoring ticks recorded yet in this session.';
    }
  });
}

if (copyLogsBtn) {
  copyLogsBtn.addEventListener('click', () => {
    const text = sessionLogEntries.join('\n────────────────────────────────────────\n');
    if (!text) { notify('No logs to copy'); return; }
    if (navigator.clipboard && navigator.clipboard.writeText) {
      navigator.clipboard.writeText(text).then(() => notify('Session logs copied')).catch(() => notify('Copy failed', 'warning'));
    } else {
      notify('Clipboard unavailable', 'warning');
    }
  });
}

if (clearLogsBtn) {
  clearLogsBtn.addEventListener('click', () => {
    sessionLogEntries.length = 0;
    if (sessionLogsOutput) sessionLogsOutput.textContent = 'No monitoring ticks recorded yet in this session.';
    notify('Session logs cleared');
  });
}

function applyHeroVisualState(mode, titleText, descText, statusText, headerText, loopVal, loopNote, footerText) {
  const isActive = mode === 'active';
  const isFailClosed = mode === 'fail-closed';

  if (shieldActive) shieldActive.hidden = !isActive;
  if (shieldStopped) shieldStopped.hidden = isActive;

  if (heroCard) {
    heroCard.classList.remove('hero-card-pop');
    void heroCard.offsetWidth;
    heroCard.classList.add('hero-card-pop');
  }
  if (heroDesc) {
    heroDesc.classList.remove('hero-desc-swap');
    void heroDesc.offsetWidth;
    heroDesc.classList.add('hero-desc-swap');
  }

  if (pauseBtnText) pauseBtnText.textContent = isActive || isFailClosed ? 'Pause Monitoring' : 'Start Monitoring';
  if (heroTitle) heroTitle.textContent = titleText;
  if (heroDesc) heroDesc.textContent = descText;
  if (heroStatusText) heroStatusText.textContent = statusText;
  if (headerStatusText) headerStatusText.textContent = headerText;
  if (statLoopValue) statLoopValue.textContent = loopVal;
  if (statLoopNote) statLoopNote.textContent = loopNote;
  if (footerStatus) footerStatus.textContent = footerText;

  if (isActive) {
    if (heroCard) heroCard.className = 'hero-card-transition hero-card-pop h-full lg:col-span-7 bg-gradient-to-br from-surface-container-highest to-surface-container border border-outline-variant rounded-xl p-5 flex flex-col justify-between gap-5';
    if (heroStatusPill) heroStatusPill.className = 'hero-card-transition inline-flex items-center self-start gap-2 bg-success-container border border-success-border text-on-success-container rounded-full px-3 py-1';
    if (heroStatusDot) heroStatusDot.className = 'hero-card-transition w-2 h-2 rounded-full bg-success';
    if (headerStatusPill) headerStatusPill.className = 'inline-flex items-center gap-2 px-3 py-1.5 rounded-full bg-success-container border border-success-border text-on-success-container';
    if (headerStatusDot) headerStatusDot.className = 'w-2 h-2 rounded-full bg-success';
    if (statLoopNote) statLoopNote.className = 'font-body text-body-sm text-success tabular-nums';
    if (footerDot) footerDot.className = 'w-2 h-2 rounded-full bg-success';
  } else {
    if (heroCard) heroCard.className = 'hero-card-transition hero-card-pop h-full lg:col-span-7 bg-gradient-to-br from-surface-container-highest to-surface-container border border-warning-border rounded-xl p-5 flex flex-col justify-between gap-5';
    if (heroStatusPill) heroStatusPill.className = 'hero-card-transition inline-flex items-center self-start gap-2 bg-warning-container border border-warning-border text-on-warning-container rounded-full px-3 py-1';
    if (heroStatusDot) heroStatusDot.className = 'hero-card-transition w-2 h-2 rounded-full bg-warning';
    if (headerStatusPill) headerStatusPill.className = 'inline-flex items-center gap-2 px-3 py-1.5 rounded-full bg-warning-container border border-warning-border text-on-warning-container';
    if (headerStatusDot) headerStatusDot.className = 'w-2 h-2 rounded-full bg-warning';
    if (statLoopNote) statLoopNote.className = 'font-body text-body-sm text-warning tabular-nums';
    if (footerDot) footerDot.className = 'w-2 h-2 rounded-full bg-warning';
  }
}

function renderStateSnapshot(snap) {
  if (!snap) return;

  const running = !!snap.monitoringRunning;
  const modelReady = !!snap.modelReady;
  const scheduleActive = !!snap.scheduleActive;
  const targetCount = Number(snap.targetCount ?? 0);
  const windowCount = Number(snap.scheduleWindowCount ?? 0);
  const adapterName = snap.captureAdapter || 'Win32WindowCaptureAdapter';
  const shortAdapter = adapterName.includes('Win32') ? 'Win32' : adapterName.replace(/Adapter.*$/, '') || 'Stub';

  isPaused = !running;

  if (statTargetsValue) statTargetsValue.textContent = String(targetCount);
  if (statCaptureValue) statCaptureValue.textContent = shortAdapter;
  if (statCaptureNote) statCaptureNote.textContent = snap.allowWholeDesktopFallback ? 'Fallback allowed' : 'Window capture only';

  if (statModelValue) {
    statModelValue.textContent = modelReady ? 'Ready' : 'Fail-Closed';
    statModelValue.className = modelReady
      ? 'font-headline text-headline-md text-success'
      : 'font-headline text-headline-md text-warning';
  }
  if (statModelNote) {
    statModelNote.textContent = `${snap.modelSource === 'configured' ? 'Custom' : 'Bundled'} · ${snap.modelStatusReason || 'unknown'}`;
  }

  if (healthScheduleState) {
    healthScheduleState.textContent = `${scheduleActive ? 'Active' : 'Inactive'} · ${snap.scheduleReasonCode || 'unknown'}`;
    healthScheduleState.className = scheduleActive
      ? 'font-label text-label-md text-success'
      : 'font-label text-label-md text-warning';
  }
  if (healthActiveWindow) healthActiveWindow.textContent = snap.activeWindowId || 'None';
  if (healthCaptureAdapter) healthCaptureAdapter.textContent = adapterName;
  if (healthDesktopFallback) {
    healthDesktopFallback.textContent = snap.allowWholeDesktopFallback ? 'True' : 'False';
    healthDesktopFallback.className = snap.allowWholeDesktopFallback
      ? 'font-label text-label-md text-warning'
      : 'font-label text-label-md text-success';
  }
  if (healthWindowsCount) healthWindowsCount.textContent = `${windowCount} configured`;
  if (healthTimeZone) {
    healthTimeZone.textContent = snap.timeZoneDisplayName || snap.timeZoneId || 'System local';
  }

  if (quickTargetsSubtitle) {
    quickTargetsSubtitle.textContent = `${targetCount} saved target${targetCount === 1 ? '' : 's'} · Manage target policies`;
  }
  if (quickScheduleSubtitle) {
    quickScheduleSubtitle.textContent = `${windowCount} local enforcement window${windowCount === 1 ? '' : 's'}`;
  }

  const tzText = document.getElementById('timeZoneText');
  if (tzText && (snap.timeZoneDisplayName || snap.timeZoneId)) {
    tzText.textContent = snap.timeZoneDisplayName || snap.timeZoneId;
  }

  const targetsCountBadge = document.getElementById('targetsCountBadge');
  if (targetsCountBadge) {
    targetsCountBadge.textContent = `${targetCount} saved target${targetCount === 1 ? '' : 's'}`;
  }

  if (running && modelReady) {
    const tickLabel = lastTickCount > 0 ? `Healthy · ${lastTickCount} tick${lastTickCount === 1 ? '' : 's'}` : 'Healthy · running';
    applyHeroVisualState(
      'active',
      'Protection is running',
      'The monitoring loop is healthy. Only selected applications are checked while they are actively in use.',
      `Monitoring loop · Active-${lastHealthOverall}`,
      'Monitoring Active',
      'Active',
      tickLabel,
      `Monitoring loop: Active-${lastHealthOverall}`
    );
  } else if (running && !modelReady) {
    applyHeroVisualState(
      'fail-closed',
      'Fail-closed monitoring active',
      `Monitoring loop is running, but the ONNX model is unavailable (${snap.modelStatusReason || 'unverified'}). No frames are bypassed silently.`,
      'Monitoring loop · Fail-Closed',
      'Fail-Closed Active',
      'Fail-Closed',
      `Model · ${snap.modelStatusReason || 'not_ready'}`,
      'Monitoring loop: Fail-Closed'
    );
  } else {
    applyHeroVisualState(
      'paused',
      'Protection is paused',
      'Monitoring loop is paused. Selected applications are not being checked until you start monitoring.',
      'Monitoring loop · Paused',
      'Monitoring Paused',
      'Paused',
      'Standby · manual pause',
      'Monitoring loop: Paused'
    );
  }

  if (timedLockCard) {
    if (scheduleActive && snap.activeWindowId) {
      timedLockCard.hidden = false;
      if (timedLockLabel) timedLockLabel.textContent = `Active timed lock · ${snap.activeWindowId}`;
      if (lockProgressFill) lockProgressFill.style.width = '100%';
      if (lockProgressText) lockProgressText.textContent = 'Active';
    } else {
      timedLockCard.hidden = true;
    }
  }

  const nowTime = new Date().toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' });
  if (footerLastRefresh) {
    footerLastRefresh.textContent = `· Last refresh: ${nowTime}`;
  }

  if (typeof snap.language === 'string') applyLanguage(snap.language);
  updateDetectionLockUi(!!snap.detectionSettingsLocked);
}

function renderMonitoringSnapshot(snap) {
  if (!snap) return;
  lastTickCount = Number(snap.tickCount ?? lastTickCount);
  lastHealthOverall = snap.healthOverall || 'Healthy';

  if (snap.lastLogEntry) {
    appendLogEntry(snap.lastLogEntry);
  }

  if (snap.isRunning) {
    if (statLoopNote) statLoopNote.textContent = `${lastHealthOverall} · ${lastTickCount} tick${lastTickCount === 1 ? '' : 's'}`;
    if (heroStatusText) heroStatusText.textContent = `Monitoring loop · ${snap.statusLabel || `Active-${lastHealthOverall}`}`;
    if (footerStatus) footerStatus.textContent = `Monitoring loop: ${snap.statusLabel || `Active-${lastHealthOverall}`}`;
  }
  const nowTime = new Date().toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' });
  if (footerLastRefresh) {
    footerLastRefresh.textContent = `· Last tick: ${nowTime}`;
  }
}

if (pauseBtn) {
  pauseBtn.addEventListener('click', () => {
    if (!hasWebView) {
      notify('Monitoring toggle requires the Windows desktop app');
      return;
    }
    if (isPaused) {
      sendHost('monitoring.start');
      notify('Starting monitoring…');
    } else {
      sendHost('monitoring.pause');
      notify('Pausing monitoring…');
    }
  });
}

if (refreshStatusBtn) {
  refreshStatusBtn.addEventListener('click', () => {
    if (hasWebView) {
      sendHost('state.refresh');
      notify('Refreshing protection status…');
    } else {
      notify('Status refreshed (preview mode)');
    }
  });
}

if (runSingleCheckBtn) {
  runSingleCheckBtn.addEventListener('click', () => {
    if (hasWebView) {
      sendHost('monitoring.runSingleCheck');
      notify('Running single check…');
    } else {
      notify('Single check requires the Windows desktop app');
    }
  });
}

// Targets
const checkSvg = '<svg width="14" height="14" viewBox="0 0 16 16" aria-hidden="true"><path class="check-path" d="M3.2 8.4l3.1 3.2 6.5-7" fill="none" stroke="#ffffff" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"></path></svg>';

let discoverMode = 'running';
let discoveredItems = [];
let selectedDiscoveredIndex = -1;
let savedTargetItems = [];
let selectedSavedPolicyId = null;

const appsTableBody = document.getElementById('appsTableBody');
const savedTargetsTableBody = document.getElementById('savedTargetsTableBody');
const chkOnlyWithWindows = document.getElementById('chkOnlyWithWindows');
const onlyWithWindowsLabel = document.getElementById('onlyWithWindowsLabel');
const chkSingleTerminate = document.getElementById('chkSingleTerminate');
const inputSigner = document.getElementById('inputSigner');
const browseExeBtn = document.getElementById('browseExeBtn');
const refreshAppsBtn = document.getElementById('refreshAppsBtn');
const addTargetBtn = document.getElementById('addTargetBtn');
const removeTargetBtn = document.getElementById('removeTargetBtn');
const appSearch = document.getElementById('appSearch');
const selectedDiscoveredHint = document.getElementById('selectedDiscoveredHint');

function updateSelectedDiscoveredHint() {
  if (!selectedDiscoveredHint) return;
  const item = selectedDiscoveredIndex >= 0 ? discoveredItems[selectedDiscoveredIndex] : null;
  selectedDiscoveredHint.textContent = item
    ? `Selected: ${item.displayName || item.executablePath}`
    : 'No app selected';
}

function updateRemoveTargetButtonState() {
  if (!removeTargetBtn) return;
  removeTargetBtn.disabled = !selectedSavedPolicyId;
}

function updateDiscoverModeUi() {
  document.querySelectorAll('.segment-btn').forEach(btn => {
    const isCurrent = btn.dataset.mode === discoverMode;
    btn.className = isCurrent
      ? 'segment-btn is-popping px-3 py-1.5 rounded-sm bg-primary-deep text-on-primary-deep font-label text-label-sm'
      : 'segment-btn px-3 py-1.5 rounded-sm text-outline hover:text-on-surface font-label text-label-sm';
    btn.setAttribute('aria-pressed', isCurrent ? 'true' : 'false');
  });
  if (onlyWithWindowsLabel) {
    onlyWithWindowsLabel.hidden = discoverMode === 'installed';
  }
}

function requestDiscover() {
  if (!hasWebView) return;
  if (appsTableBody) {
    appsTableBody.innerHTML = `<tr><td colspan="4" class="px-4 py-6 text-center font-body text-body-sm text-outline" data-design-text-token="body-sm">Loading ${discoverMode === 'installed' ? 'installed' : 'running'} applications…</td></tr>`;
  }
  sendHost('targets.discover', {
    mode: discoverMode,
    onlyWithWindows: discoverMode === 'installed' ? false : (chkOnlyWithWindows ? chkOnlyWithWindows.checked : true)
  });
}

function bindDiscoverRowSelection() {
  if (!appsTableBody) return;
  appsTableBody.querySelectorAll('.app-row').forEach(row => {
    row.addEventListener('click', () => {
      const idx = parseInt(row.dataset.index || '-1', 10);
      if (idx < 0 || idx >= discoveredItems.length) return;
      selectedDiscoveredIndex = idx;

      appsTableBody.querySelectorAll('.app-row').forEach(r => {
        const isSel = parseInt(r.dataset.index || '-1', 10) === selectedDiscoveredIndex;
        r.dataset.selected = isSel ? 'true' : 'false';
        r.className = isSel
          ? 'app-row bg-primary-deep/40 hover:bg-surface-container-high cursor-pointer'
          : 'app-row hover:bg-surface-container-high cursor-pointer';
        const iconBox = r.querySelector('.app-icon-box');
        if (iconBox) {
          iconBox.className = isSel
            ? 'app-icon-box w-8 h-8 shrink-0 rounded-sm bg-primary-deep border border-primary text-primary-tint grid place-items-center font-headline text-label-md'
            : 'app-icon-box w-8 h-8 shrink-0 rounded-sm bg-surface-container-high border border-outline-variant text-primary-tint grid place-items-center font-headline text-label-md';
        }
        const pill = r.querySelector('.state-pill');
        if (pill) {
          pill.className = isSel
            ? 'state-pill inline-flex items-center gap-1.5 px-2.5 py-1 rounded-sm bg-primary text-on-primary font-label text-label-sm'
            : 'state-pill inline-flex items-center gap-1.5 px-2.5 py-1 rounded-sm bg-surface-container-high border border-outline-variant text-on-surface-variant font-label text-label-sm';
          pill.innerHTML = `<span data-design-text-token="label-sm">${isSel ? 'Selected' : 'Available'}</span>`;
        }
        const indicator = r.querySelector('.select-indicator');
        if (indicator) {
          indicator.className = isSel
            ? 'select-indicator w-6 h-6 rounded-sm bg-primary border border-primary grid place-items-center'
            : 'select-indicator w-6 h-6 rounded-sm bg-surface-container border border-outline-variant grid place-items-center';
          indicator.innerHTML = isSel ? checkSvg : '';
        }
      });

      updateSelectedDiscoveredHint();
    });
  });
}

function applyAppSearchFilter() {
  if (!appsTableBody) return;
  const q = appSearch ? appSearch.value.trim().toLowerCase() : '';
  appsTableBody.querySelectorAll('.app-row').forEach(row => {
    row.hidden = q !== '' && !row.innerText.toLowerCase().includes(q);
  });
}

function renderDiscoveredApps(items, mode) {
  if (mode === 'installed' || mode === 'running') {
    discoverMode = mode;
    updateDiscoverModeUi();
  }
  discoveredItems = Array.isArray(items) ? items : [];
  selectedDiscoveredIndex = discoveredItems.length > 0 ? 0 : -1;

  if (!appsTableBody) return;
  if (discoveredItems.length === 0) {
    appsTableBody.innerHTML = `<tr><td colspan="4" class="px-4 py-6 text-center font-body text-body-sm text-outline" data-design-text-token="body-sm">No matching ${discoverMode === 'installed' ? 'installed' : 'running'} applications found.</td></tr>`;
    updateSelectedDiscoveredHint();
    return;
  }

  appsTableBody.innerHTML = discoveredItems.map((item, idx) => {
    const selected = idx === selectedDiscoveredIndex;
    const name = item.displayName || item.executablePath || 'Unknown';
    const initial = name.trim().charAt(0).toUpperCase() || '?';
    const subParts = [];
    if (typeof item.windowCount === 'number' && item.windowCount > 0) {
      subParts.push(`${item.windowCount} window${item.windowCount === 1 ? '' : 's'}`);
    }
    if (typeof item.instanceCount === 'number' && item.instanceCount > 1) {
      subParts.push(`${item.instanceCount} instances`);
    }
    if (item.signer) subParts.push(item.signer);
    const subLine = subParts.join(' · ') || (discoverMode === 'installed' ? 'Installed application' : 'Accessible process');
    const pidLabel = item.processId ? String(item.processId) : '—';

    return `
      <tr class="app-row ${selected ? 'bg-primary-deep/40' : ''} hover:bg-surface-container-high cursor-pointer" data-index="${idx}" data-selected="${selected ? 'true' : 'false'}">
        <td class="px-4 py-3">
          <div class="flex items-center gap-3">
            <div class="app-icon-box w-8 h-8 shrink-0 rounded-sm ${selected ? 'bg-primary-deep border border-primary' : 'bg-surface-container-high border border-outline-variant'} text-primary-tint grid place-items-center font-headline text-label-md">${escapeHtml(initial)}</div>
            <div class="flex flex-col">
              <span class="font-label text-label-md text-on-surface" data-design-text-token="label-md">${escapeHtml(name)}</span>
              <span class="font-body text-body-sm text-outline tabular-nums" data-design-text-token="body-sm">${escapeHtml(subLine)}</span>
            </div>
          </div>
        </td>
        <td class="px-4 py-3 font-mono text-mono-sm text-on-surface-variant tabular-nums" data-design-text-token="mono-sm">${escapeHtml(pidLabel)}</td>
        <td class="px-4 py-3 font-mono text-mono-sm text-on-surface-variant break-all" data-design-text-token="mono-sm">${escapeHtml(item.executablePath || '')}</td>
        <td class="px-4 py-3 text-right">
          <div class="inline-flex items-center justify-end gap-2.5">
            <span class="state-pill inline-flex items-center gap-1.5 px-2.5 py-1 rounded-sm ${selected ? 'bg-primary text-on-primary' : 'bg-surface-container-high border border-outline-variant text-on-surface-variant'} font-label text-label-sm">
              <span data-design-text-token="label-sm">${selected ? 'Selected' : 'Available'}</span>
            </span>
            <span class="select-indicator w-6 h-6 rounded-sm ${selected ? 'bg-primary border border-primary' : 'bg-surface-container border border-outline-variant'} grid place-items-center" aria-hidden="true">${selected ? checkSvg : ''}</span>
          </div>
        </td>
      </tr>`;
  }).join('');

  bindDiscoverRowSelection();
  applyAppSearchFilter();
  updateSelectedDiscoveredHint();
}

function renderSavedTargets(items) {
  savedTargetItems = Array.isArray(items) ? items : [];
  const badge = document.getElementById('targetsCountBadge');
  if (badge) badge.textContent = `${savedTargetItems.length} saved target${savedTargetItems.length === 1 ? '' : 's'}`;

  if (!savedTargetsTableBody) return;
  if (savedTargetItems.length === 0) {
    selectedSavedPolicyId = null;
    savedTargetsTableBody.innerHTML = '<tr><td colspan="6" class="px-4 py-6 text-center font-body text-body-sm text-outline" data-design-text-token="body-sm">No saved target policies yet.</td></tr>';
    updateRemoveTargetButtonState();
    return;
  }

  if (!selectedSavedPolicyId || !savedTargetItems.some(t => t.policyId === selectedSavedPolicyId)) {
    selectedSavedPolicyId = savedTargetItems[0].policyId;
  }

  savedTargetsTableBody.innerHTML = savedTargetItems.map(t => {
    const isSel = t.policyId === selectedSavedPolicyId;
    const enabled = t.enabled !== false;
    const signerText = t.signerSubjectContains ? t.signerSubjectContains : '(none)';
    const termText = t.allowSingleProcessTermination ? 'Opt-in Terminate' : 'Graceful Only';
    return `
      <tr class="saved-target-row cursor-pointer ${isSel ? 'bg-primary-deep/40' : 'hover:bg-surface-container-high'} ${enabled ? '' : 'opacity-70'}" data-policy-id="${escapeHtml(t.policyId)}">
        <td class="px-4 py-3 font-mono text-mono-sm text-on-surface-variant" data-design-text-token="mono-sm">${escapeHtml(t.policyId)}</td>
        <td class="px-4 py-3 font-label text-label-md text-on-surface" data-design-text-token="label-md">${escapeHtml(t.displayName || t.policyId)}</td>
        <td class="px-4 py-3 font-mono text-mono-sm text-on-surface-variant break-all" data-design-text-token="mono-sm">${escapeHtml(t.executablePath || '')}</td>
        <td class="px-4 py-3 font-body text-body-sm text-outline" data-design-text-token="body-sm">${escapeHtml(signerText)}</td>
        <td class="px-4 py-3 font-body text-body-sm text-on-surface-variant" data-design-text-token="body-sm">${escapeHtml(termText)}</td>
        <td class="px-4 py-3 text-right whitespace-nowrap">
          <div class="inline-flex items-center gap-2">
            <button type="button" class="toggle-target-btn px-2.5 py-1 rounded-sm ${enabled ? 'bg-success-container border border-success-border text-on-success-container' : 'bg-surface-container-high border border-outline-variant text-outline'} font-label text-label-sm" data-policy-id="${escapeHtml(t.policyId)}">${enabled ? 'Enabled' : 'Disabled'}</button>
            <button type="button" class="remove-target-row-btn px-2.5 py-1 rounded-sm bg-surface-container-high border border-outline-variant text-on-surface-variant hover:text-on-surface hover:border-warning font-label text-label-sm" data-policy-id="${escapeHtml(t.policyId)}">Remove</button>
          </div>
        </td>
      </tr>`;
  }).join('');

  savedTargetsTableBody.querySelectorAll('.saved-target-row').forEach(row => {
    row.addEventListener('click', () => {
      selectedSavedPolicyId = row.dataset.policyId;
      renderSavedTargets(savedTargetItems);
    });
  });

  savedTargetsTableBody.querySelectorAll('.toggle-target-btn').forEach(btn => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      const policyId = btn.dataset.policyId;
      const target = savedTargetItems.find(item => item.policyId === policyId);
      if (!policyId || !target) return;
      const nextEnabled = target.enabled === false;
      if (!hasWebView) {
        notify(`Would ${nextEnabled ? 'enable' : 'disable'} target: ${policyId}`);
        return;
      }
      sendHost('targets.toggle', { policyId, enabled: nextEnabled });
    });
  });

  savedTargetsTableBody.querySelectorAll('.remove-target-row-btn').forEach(btn => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      const policyId = btn.dataset.policyId;
      if (!policyId) return;
      if (!hasWebView) {
        notify(`Would remove target: ${policyId}`);
        return;
      }
      sendHost('targets.remove', { policyId });
    });
  });

  updateRemoveTargetButtonState();
}

document.querySelectorAll('.segment-btn').forEach(btn => {
  btn.addEventListener('click', () => {
    discoverMode = btn.dataset.mode === 'installed' ? 'installed' : 'running';
    updateDiscoverModeUi();
    if (hasWebView) {
      requestDiscover();
    } else {
      notify(discoverMode === 'running' ? 'Showing running applications (preview)' : 'Showing installed applications (preview)');
    }
  });
});

if (refreshAppsBtn) {
  refreshAppsBtn.addEventListener('click', () => {
    if (hasWebView) requestDiscover();
    else notify('Refreshed apps (preview)');
  });
}

if (chkOnlyWithWindows) {
  chkOnlyWithWindows.addEventListener('change', () => {
    if (hasWebView && discoverMode === 'running') {
      requestDiscover();
    }
  });
}

if (browseExeBtn) {
  browseExeBtn.addEventListener('click', () => {
    if (hasWebView) {
      sendHost('targets.browseExe');
    } else {
      notify('File picker opens in the Windows desktop app');
    }
  });
}

if (addTargetBtn) {
  addTargetBtn.addEventListener('click', () => {
    if (!hasWebView) {
      notify('Adding targets requires the Windows desktop app');
      return;
    }
    const item = selectedDiscoveredIndex >= 0 ? discoveredItems[selectedDiscoveredIndex] : null;
    if (!item || !item.executablePath) {
      notify('Select an application from the list first', 'warning');
      return;
    }
    sendHost('targets.add', {
      displayName: item.displayName || item.executablePath,
      executablePath: item.executablePath,
      processId: item.processId || 0,
      signerSubjectContains: inputSigner ? inputSigner.value.trim() : '',
      allowSingleProcessTermination: chkSingleTerminate ? chkSingleTerminate.checked : false
    });
  });
}

if (removeTargetBtn) {
  removeTargetBtn.addEventListener('click', () => {
    if (!hasWebView) {
      notify('Removing targets requires the Windows desktop app');
      return;
    }
    if (!selectedSavedPolicyId) {
      notify('Select a saved target policy to remove', 'warning');
      return;
    }
    sendHost('targets.remove', { policyId: selectedSavedPolicyId });
  });
}

if (appSearch) {
  appSearch.addEventListener('input', applyAppSearchFilter);
}

// Schedule
const overnightToggleBtn = document.getElementById('overnightToggleBtn');
const overnightCollapse = document.getElementById('overnightCollapse');
const overnightChevron = document.getElementById('overnightChevron');
if (overnightToggleBtn && overnightCollapse && overnightChevron) {
  overnightToggleBtn.addEventListener('click', () => {
    const next = overnightCollapse.dataset.open === 'true' ? 'false' : 'true';
    overnightCollapse.dataset.open = next;
    overnightChevron.dataset.open = next;
    overnightToggleBtn.setAttribute('aria-expanded', next);
  });
}

const dayShortMap = { Sunday: 'Sun', Monday: 'Mon', Tuesday: 'Tue', Wednesday: 'Wed', Thursday: 'Thu', Friday: 'Fri', Saturday: 'Sat' };

function setDayPillState(pill, on) {
  pill.dataset.on = on ? 'true' : 'false';
  pill.className = on
    ? 'day-pill px-3 py-1.5 rounded-sm bg-primary-deep border border-primary text-on-primary-deep font-label text-label-sm'
    : 'day-pill px-3 py-1.5 rounded-sm bg-surface-container-lowest border border-outline-variant text-outline font-label text-label-sm';
}

document.querySelectorAll('.day-pill').forEach(pill => {
  pill.addEventListener('click', () => {
    const isOn = pill.dataset.on === 'true';
    setDayPillState(pill, !isOn);
    pill.classList.remove('is-popping');
    void pill.offsetWidth;
    pill.classList.add('is-popping');
  });
});

function getSelectedDays() {
  const result = [];
  document.querySelectorAll('.day-pill').forEach(pill => {
    if (pill.dataset.on === 'true' && pill.dataset.day) {
      result.push(pill.dataset.day);
    }
  });
  return result;
}

const pickerState = {
  activeStep: 'start',
  mode: 'hour',
  start: { hour: 9, minute: 0, savedHour: 9, savedMinute: 0 },
  end:   { hour: 17, minute: 0, savedHour: 17, savedMinute: 0 }
};
let currentArmDeg = 270;
let stepAdvanceTimer = null;

const stepStartBtn = document.getElementById('stepStartBtn');
const stepEndBtn = document.getElementById('stepEndBtn');
const summaryStart = document.getElementById('summaryStart');
const summaryEnd = document.getElementById('summaryEnd');
const startTimeInput = document.getElementById('startTimeInput');
const endTimeInput = document.getElementById('endTimeInput');
const scheduleFormStatus = document.getElementById('scheduleFormStatus');
let pendingSaveWindowId = null;

function setScheduleFormStatus(msg, level = 'info') {
  if (!scheduleFormStatus) return;
  if (!msg) {
    scheduleFormStatus.hidden = true;
    scheduleFormStatus.textContent = '';
    return;
  }
  scheduleFormStatus.textContent = msg;
  scheduleFormStatus.className = 'rounded-md border px-3 py-2 font-body text-body-sm';
  if (level === 'error') {
    scheduleFormStatus.classList.add('bg-error-container', 'border-error', 'text-on-surface');
  } else if (level === 'warning') {
    scheduleFormStatus.classList.add('bg-warning-container', 'border-warning-border', 'text-on-warning-container');
  } else if (level === 'success') {
    scheduleFormStatus.classList.add('bg-success-container', 'border-success-border', 'text-on-success-container');
  } else {
    scheduleFormStatus.classList.add('bg-surface-container-lowest', 'border-primary', 'text-on-surface');
  }
  scheduleFormStatus.hidden = false;
}

function formatHm(t) {
  return `${String(t.hour).padStart(2, '0')}:${String(t.minute).padStart(2, '0')}`;
}

function generateWindowId(startLocal, endLocal) {
  const base = `window-${startLocal.replace(':', '')}-${endLocal.replace(':', '')}`;
  const existing = new Set(scheduleWindows.map(w => String(w.windowId || '').toLowerCase()));
  if (!existing.has(base.toLowerCase())) return base;
  let n = 2;
  while (existing.has(`${base}-${n}`.toLowerCase())) n++;
  return `${base}-${n}`;
}
const pickerActiveLabel = document.getElementById('pickerActiveLabel');
const pickerHourBtn = document.getElementById('pickerHourBtn');
const pickerMinBtn = document.getElementById('pickerMinBtn');
const clockArm = document.getElementById('clockArm');
const clockLine = document.getElementById('clockLine');
const clockKnob = document.getElementById('clockKnob');
const clockNumbers = document.getElementById('clockNumbers');

function setArm(targetDeg, radius) {
  if (!clockArm || !clockLine || !clockKnob) return;
  const normCurrent = ((currentArmDeg % 360) + 360) % 360;
  let delta = targetDeg - normCurrent;
  if (delta > 180) delta -= 360;
  if (delta < -180) delta += 360;
  currentArmDeg += delta;
  clockArm.style.transform = `rotate(${currentArmDeg}deg)`;
  clockLine.style.height = `${radius}px`;
  clockKnob.style.top = `${-(radius + 16)}px`;
}

function renderUnifiedPicker() {
  if (!stepStartBtn || !stepEndBtn || !summaryStart || !summaryEnd || !pickerActiveLabel || !pickerHourBtn || !pickerMinBtn || !clockNumbers) return;
  const step = pickerState.activeStep;
  const cur = pickerState[step];
  const startHm = formatHm(pickerState.start);
  const endHm = formatHm(pickerState.end);
  summaryStart.textContent = startHm;
  summaryEnd.textContent = endHm;
  if (startTimeInput && document.activeElement !== startTimeInput) startTimeInput.value = startHm;
  if (endTimeInput && document.activeElement !== endTimeInput) endTimeInput.value = endHm;
  stepStartBtn.setAttribute('aria-selected', step === 'start' ? 'true' : 'false');
  stepEndBtn.setAttribute('aria-selected', step === 'end' ? 'true' : 'false');
  const activeTabCls = 'flex items-center justify-between gap-2 px-3 py-2 rounded bg-primary-deep border border-primary text-on-primary-deep font-label text-label-sm transition-colors focus:outline-none focus-visible:ring-2 focus-visible:ring-primary-tint';
  const inactiveTabCls = 'flex items-center justify-between gap-2 px-3 py-2 rounded bg-surface-container border border-outline-variant text-outline hover:text-on-surface font-label text-label-sm transition-colors focus:outline-none focus-visible:ring-2 focus-visible:ring-primary-tint';
  stepStartBtn.className = step === 'start' ? activeTabCls : inactiveTabCls;
  stepEndBtn.className = step === 'end' ? activeTabCls : inactiveTabCls;
  pickerActiveLabel.textContent = step === 'start' ? 'Start time' : 'End time';
  const nextBtn = document.getElementById('pickerNextOkBtn');
  if (nextBtn) nextBtn.textContent = step === 'start' ? 'NEXT: END TIME' : 'OK';
  pickerHourBtn.textContent = String(cur.hour).padStart(2, '0');
  pickerMinBtn.textContent = String(cur.minute).padStart(2, '0');
  pickerHourBtn.className = `font-display text-display-lg tabular-nums leading-none px-1.5 py-0.5 rounded-sm focus:outline-none focus-visible:ring-2 focus-visible:ring-primary-tint ${pickerState.mode === 'hour' ? 'text-on-primary' : 'text-primary-tint/60'}`;
  pickerMinBtn.className = `font-display text-display-lg tabular-nums leading-none px-1.5 py-0.5 rounded-sm focus:outline-none focus-visible:ring-2 focus-visible:ring-primary-tint ${pickerState.mode === 'minute' ? 'text-on-primary' : 'text-primary-tint/60'}`;

  const cx = 112, cy = 112, outerR = 86, innerR = 54;
  let targetDeg = 0, activeR = outerR;
  if (pickerState.mode === 'hour') {
    targetDeg = (cur.hour % 12) * 30;
    activeR = (cur.hour === 0 || cur.hour >= 13) ? innerR : outerR;
  } else {
    targetDeg = cur.minute * 6;
  }
  setArm(targetDeg, activeR);
  clockNumbers.innerHTML = '';

  if (pickerState.mode === 'hour') {
    [12, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11].forEach((h, i) => {
      const angle = (i * 30) * (Math.PI / 180);
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.textContent = String(h);
      btn.className = `absolute w-8 h-8 -translate-x-1/2 -translate-y-1/2 rounded-full flex items-center justify-center font-label text-label-sm tabular-nums transition-colors ${cur.hour === h ? 'text-on-primary' : 'text-on-surface hover:bg-surface-container-highest'}`;
      btn.style.left = `${cx + outerR * Math.sin(angle)}px`;
      btn.style.top = `${cy - outerR * Math.cos(angle)}px`;
      btn.addEventListener('click', () => {
        clearTimeout(stepAdvanceTimer);
        cur.hour = h;
        renderUnifiedPicker();
        stepAdvanceTimer = setTimeout(() => { pickerState.mode = 'minute'; renderUnifiedPicker(); }, 220);
      });
      clockNumbers.appendChild(btn);
    });
    [0, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23].forEach((h, i) => {
      const angle = (i * 30) * (Math.PI / 180);
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.textContent = String(h).padStart(2, '0');
      btn.className = `absolute w-7 h-7 -translate-x-1/2 -translate-y-1/2 rounded-full flex items-center justify-center font-label text-label-sm tabular-nums transition-colors ${cur.hour === h ? 'text-on-primary' : 'text-outline hover:text-on-surface hover:bg-surface-container-highest'}`;
      btn.style.left = `${cx + innerR * Math.sin(angle)}px`;
      btn.style.top = `${cy - innerR * Math.cos(angle)}px`;
      btn.addEventListener('click', () => {
        clearTimeout(stepAdvanceTimer);
        cur.hour = h;
        renderUnifiedPicker();
        stepAdvanceTimer = setTimeout(() => { pickerState.mode = 'minute'; renderUnifiedPicker(); }, 220);
      });
      clockNumbers.appendChild(btn);
    });
  } else {
    for (let i = 0; i < 12; i++) {
      const m = i * 5;
      const angle = (i * 30) * (Math.PI / 180);
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.textContent = String(m).padStart(2, '0');
      btn.className = `absolute w-8 h-8 -translate-x-1/2 -translate-y-1/2 rounded-full flex items-center justify-center font-label text-label-sm tabular-nums transition-colors ${cur.minute === m ? 'text-on-primary' : 'text-on-surface hover:bg-surface-container-highest'}`;
      btn.style.left = `${cx + outerR * Math.sin(angle)}px`;
      btn.style.top = `${cy - outerR * Math.cos(angle)}px`;
      btn.addEventListener('click', () => {
        clearTimeout(stepAdvanceTimer);
        cur.minute = m;
        renderUnifiedPicker();
        if (pickerState.activeStep === 'start') {
          stepAdvanceTimer = setTimeout(() => { pickerState.activeStep = 'end'; pickerState.mode = 'hour'; renderUnifiedPicker(); }, 260);
        }
      });
      clockNumbers.appendChild(btn);
    }
  }
}

if (stepStartBtn) stepStartBtn.addEventListener('click', () => { clearTimeout(stepAdvanceTimer); pickerState.activeStep = 'start'; pickerState.mode = 'hour'; renderUnifiedPicker(); });
if (stepEndBtn) stepEndBtn.addEventListener('click', () => { clearTimeout(stepAdvanceTimer); pickerState.activeStep = 'end'; pickerState.mode = 'hour'; renderUnifiedPicker(); });
if (pickerHourBtn) pickerHourBtn.addEventListener('click', () => { clearTimeout(stepAdvanceTimer); pickerState.mode = 'hour'; renderUnifiedPicker(); });
if (pickerMinBtn) pickerMinBtn.addEventListener('click', () => { clearTimeout(stepAdvanceTimer); pickerState.mode = 'minute'; renderUnifiedPicker(); });
const pickerCancelBtn = document.getElementById('pickerCancelBtn');
if (pickerCancelBtn) {
  pickerCancelBtn.addEventListener('click', () => {
    clearTimeout(stepAdvanceTimer);
    pickerState.start.hour = pickerState.start.savedHour;
    pickerState.start.minute = pickerState.start.savedMinute;
    pickerState.end.hour = pickerState.end.savedHour;
    pickerState.end.minute = pickerState.end.savedMinute;
    pickerState.activeStep = 'start'; pickerState.mode = 'hour';
    renderUnifiedPicker();
    notify('Time range reset');
  });
}
const pickerNextOkBtn = document.getElementById('pickerNextOkBtn');
if (pickerNextOkBtn) {
  pickerNextOkBtn.addEventListener('click', () => {
    clearTimeout(stepAdvanceTimer);
    if (pickerState.activeStep === 'start') {
      pickerState.activeStep = 'end'; pickerState.mode = 'hour'; renderUnifiedPicker();
    } else {
      pickerState.start.savedHour = pickerState.start.hour;
      pickerState.start.savedMinute = pickerState.start.minute;
      pickerState.end.savedHour = pickerState.end.hour;
      pickerState.end.savedMinute = pickerState.end.minute;
      const startHm = formatHm(pickerState.start);
      const endHm = formatHm(pickerState.end);
      setScheduleFormStatus(`Time selected: ${startHm} → ${endHm}. Click Save Window to add it to Configured windows.`, 'info');
      notify(`Window time set: ${startHm} → ${endHm}`);
    }
  });
}

function bindTimeInput(inputEl, targetKey) {
  if (!inputEl) return;
  const sync = () => {
    const raw = String(inputEl.value || '').trim();
    const match = /^([01]\d|2[0-3]):([0-5]\d)$/.exec(raw);
    if (!match) return;
    clearTimeout(stepAdvanceTimer);
    const h = parseInt(match[1], 10);
    const m = parseInt(match[2], 10);
    pickerState[targetKey].hour = h;
    pickerState[targetKey].minute = m;
    pickerState[targetKey].savedHour = h;
    pickerState[targetKey].savedMinute = m;
    pickerState.activeStep = targetKey;
    renderUnifiedPicker();
  };
  inputEl.addEventListener('input', sync);
  inputEl.addEventListener('change', sync);
}
bindTimeInput(startTimeInput, 'start');
bindTimeInput(endTimeInput, 'end');
renderUnifiedPicker();

const nowDate = new Date();
const todayYear = nowDate.getFullYear(), todayMonth = nowDate.getMonth(), todayDay = nowDate.getDate();
const datePickerState = { activeStep: 'start', viewYear: todayYear, viewMonth: todayMonth, start: null, end: null, savedStart: null, savedEnd: null };
const monthNames = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'];
const shortMonths = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
const shortDays = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'];
function toIsoDate(y, m, d) { return `${y}-${String(m + 1).padStart(2, '0')}-${String(d).padStart(2, '0')}`; }
const todayIso = toIsoDate(todayYear, todayMonth, todayDay);
function formatShortDate(iso) { if (!iso) return 'Always'; const [, m, d] = iso.split('-').map(Number); return `${shortMonths[m - 1]} ${d}`; }
function formatBigDate(iso) { if (!iso) return 'Always active'; const [y, m, d] = iso.split('-').map(Number); const dt = new Date(y, m - 1, d); return `${shortDays[dt.getDay()]}, ${shortMonths[m - 1]} ${d}`; }

function renderDatePicker() {
  const step = datePickerState.activeStep;
  const curIso = datePickerState[step];
  const dateSummaryStart = document.getElementById('dateSummaryStart');
  const dateSummaryEnd = document.getElementById('dateSummaryEnd');
  const sBtn = document.getElementById('dateStepStartBtn');
  const eBtn = document.getElementById('dateStepEndBtn');
  const activeLbl = document.getElementById('datePickerActiveLabel');
  const bigDisp = document.getElementById('datePickerBigDisplay');
  const yearDisp = document.getElementById('datePickerYearDisplay');
  const nextOk = document.getElementById('datePickerNextOkBtn');
  const calPrev = document.getElementById('calPrevMonth');
  const calMonthLabel = document.getElementById('calMonthLabel');
  const grid = document.getElementById('calDaysGrid');
  if (!grid || !sBtn || !eBtn) return;

  if (dateSummaryStart) dateSummaryStart.textContent = formatShortDate(datePickerState.start);
  if (dateSummaryEnd) dateSummaryEnd.textContent = formatShortDate(datePickerState.end);
  sBtn.setAttribute('aria-selected', step === 'start' ? 'true' : 'false');
  eBtn.setAttribute('aria-selected', step === 'end' ? 'true' : 'false');
  const activeTabCls = 'flex items-center justify-between gap-2 px-3 py-2 rounded bg-primary-deep border border-primary text-on-primary-deep font-label text-label-sm transition-colors focus:outline-none focus-visible:ring-2 focus-visible:ring-primary-tint';
  const inactiveTabCls = 'flex items-center justify-between gap-2 px-3 py-2 rounded bg-surface-container border border-outline-variant text-outline hover:text-on-surface font-label text-label-sm transition-colors focus:outline-none focus-visible:ring-2 focus-visible:ring-primary-tint';
  sBtn.className = step === 'start' ? activeTabCls : inactiveTabCls;
  eBtn.className = step === 'end' ? activeTabCls : inactiveTabCls;
  if (activeLbl) activeLbl.textContent = step === 'start' ? 'Start date (optional)' : 'End date (optional)';
  if (bigDisp) bigDisp.textContent = formatBigDate(curIso);
  if (yearDisp) yearDisp.textContent = curIso ? curIso.split('-')[0] : String(datePickerState.viewYear);
  if (nextOk) nextOk.textContent = step === 'start' ? 'NEXT: END DATE' : 'OK';

  if (calPrev) {
    const isAtMinMonth = datePickerState.viewYear === todayYear && datePickerState.viewMonth === todayMonth;
    calPrev.disabled = isAtMinMonth;
    calPrev.className = `w-7 h-7 rounded-full flex items-center justify-center transition-colors focus:outline-none focus-visible:ring-2 focus-visible:ring-primary-tint ${isAtMinMonth ? 'text-outline/40 cursor-not-allowed' : 'text-on-surface-variant hover:bg-surface-container-highest'}`;
  }
  if (calMonthLabel) calMonthLabel.textContent = `${monthNames[datePickerState.viewMonth]} ${datePickerState.viewYear}`;
  grid.innerHTML = '';

  const firstDay = new Date(datePickerState.viewYear, datePickerState.viewMonth, 1).getDay();
  const daysInMonth = new Date(datePickerState.viewYear, datePickerState.viewMonth + 1, 0).getDate();
  for (let i = 0; i < firstDay; i++) { const e = document.createElement('span'); e.className = 'h-8'; grid.appendChild(e); }
  for (let d = 1; d <= daysInMonth; d++) {
    const iso = toIsoDate(datePickerState.viewYear, datePickerState.viewMonth, d);
    const isPast = iso < todayIso;
    const isStart = datePickerState.start === iso, isEnd = datePickerState.end === iso;
    const isInRange = datePickerState.start && datePickerState.end && iso > datePickerState.start && iso < datePickerState.end;
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.textContent = String(d);
    let cls = 'h-8 w-8 mx-auto rounded-full flex items-center justify-center font-label text-label-sm tabular-nums transition-colors ';
    if (isPast) { btn.disabled = true; cls += 'text-outline/40 cursor-not-allowed'; }
    else if (isStart || isEnd) { cls += 'bg-primary text-on-primary'; }
    else if (isInRange) { cls += 'bg-primary-deep text-on-primary-deep'; }
    else { cls += 'text-on-surface hover:bg-surface-container-highest'; }
    btn.className = cls;
    if (!isPast) {
      btn.addEventListener('click', () => {
        if (datePickerState.activeStep === 'start') {
          datePickerState.start = iso;
          if (datePickerState.end && datePickerState.end < iso) datePickerState.end = null;
          datePickerState.activeStep = 'end';
        } else {
          if (datePickerState.start && iso < datePickerState.start) { datePickerState.end = datePickerState.start; datePickerState.start = iso; }
          else { datePickerState.end = iso; }
        }
        renderDatePicker();
      });
    }
    grid.appendChild(btn);
  }
}

const dateStepStartBtn = document.getElementById('dateStepStartBtn');
const dateStepEndBtn = document.getElementById('dateStepEndBtn');
const calPrevMonth = document.getElementById('calPrevMonth');
const calNextMonth = document.getElementById('calNextMonth');
const datePickerClearBtn = document.getElementById('datePickerClearBtn');
const datePickerCancelBtn = document.getElementById('datePickerCancelBtn');
const datePickerNextOkBtn = document.getElementById('datePickerNextOkBtn');

if (dateStepStartBtn) dateStepStartBtn.addEventListener('click', () => { datePickerState.activeStep = 'start'; renderDatePicker(); });
if (dateStepEndBtn) dateStepEndBtn.addEventListener('click', () => { datePickerState.activeStep = 'end'; renderDatePicker(); });
if (calPrevMonth) {
  calPrevMonth.addEventListener('click', () => {
    if (datePickerState.viewYear === todayYear && datePickerState.viewMonth === todayMonth) return;
    datePickerState.viewMonth--;
    if (datePickerState.viewMonth < 0) { datePickerState.viewMonth = 11; datePickerState.viewYear--; }
    renderDatePicker();
  });
}
if (calNextMonth) {
  calNextMonth.addEventListener('click', () => {
    datePickerState.viewMonth++;
    if (datePickerState.viewMonth > 11) { datePickerState.viewMonth = 0; datePickerState.viewYear++; }
    renderDatePicker();
  });
}
if (datePickerClearBtn) datePickerClearBtn.addEventListener('click', () => { datePickerState.start = null; datePickerState.end = null; datePickerState.activeStep = 'start'; renderDatePicker(); notify('Optional dates cleared (Always active)'); });
if (datePickerCancelBtn) datePickerCancelBtn.addEventListener('click', () => { datePickerState.start = datePickerState.savedStart; datePickerState.end = datePickerState.savedEnd; datePickerState.activeStep = 'start'; renderDatePicker(); notify('Date range reset'); });
if (datePickerNextOkBtn) {
  datePickerNextOkBtn.addEventListener('click', () => {
    if (datePickerState.activeStep === 'start') { datePickerState.activeStep = 'end'; renderDatePicker(); }
    else {
      datePickerState.savedStart = datePickerState.start; datePickerState.savedEnd = datePickerState.end;
      const label = (datePickerState.start || datePickerState.end) ? `${formatShortDate(datePickerState.start)} → ${formatShortDate(datePickerState.end)}` : 'Always active';
      notify(`Date range set: ${label}`);
    }
  });
}
renderDatePicker();

let scheduleWindows = [];
let selectedScheduleId = null;
let lastScheduleTzDisplay = '';
const scheduleTableBody = document.getElementById('scheduleTableBody');
const windowIdInput = document.getElementById('windowId');
const selectedWindowLabel = document.getElementById('selectedWindowLabel');
const chkWindowEnabled = document.getElementById('chkWindowEnabled');
const newWindowBtn = document.getElementById('newWindowBtn');
const saveWindowBtn = document.getElementById('saveWindowBtn');
const removeWindowBtn = document.getElementById('removeWindowBtn');

function parseTimeHm(hm) {
  const parts = String(hm || '00:00').split(':');
  const h = Math.max(0, Math.min(23, parseInt(parts[0], 10) || 0));
  const m = Math.max(0, Math.min(59, parseInt(parts[1], 10) || 0));
  return { hour: h, minute: m };
}

function resetWindowEditor() {
  selectedScheduleId = null;
  if (windowIdInput) windowIdInput.value = '';
  if (selectedWindowLabel) selectedWindowLabel.textContent = 'New window';
  pickerState.start = { hour: 9, minute: 0, savedHour: 9, savedMinute: 0 };
  pickerState.end = { hour: 17, minute: 0, savedHour: 17, savedMinute: 0 };
  pickerState.activeStep = 'start';
  pickerState.mode = 'hour';
  renderUnifiedPicker();
  datePickerState.start = null;
  datePickerState.end = null;
  datePickerState.savedStart = null;
  datePickerState.savedEnd = null;
  datePickerState.activeStep = 'start';
  renderDatePicker();
  const weekdays = new Set(['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday']);
  document.querySelectorAll('.day-pill').forEach(pill => setDayPillState(pill, weekdays.has(pill.dataset.day)));
  if (chkWindowEnabled) chkWindowEnabled.checked = true;
  if (removeWindowBtn) removeWindowBtn.disabled = true;
  setScheduleFormStatus('');
  if (windowIdInput) windowIdInput.focus();
}

function loadWindowIntoEditor(w) {
  if (!w) return;
  selectedScheduleId = w.windowId;
  if (windowIdInput) windowIdInput.value = w.windowId || '';
  if (selectedWindowLabel) selectedWindowLabel.textContent = `Editing window: ${w.windowId || 'new'}`;

  const s = parseTimeHm(w.startLocal);
  const e = parseTimeHm(w.endLocal);
  pickerState.start = { hour: s.hour, minute: s.minute, savedHour: s.hour, savedMinute: s.minute };
  pickerState.end = { hour: e.hour, minute: e.minute, savedHour: e.hour, savedMinute: e.minute };
  renderUnifiedPicker();

  datePickerState.start = w.startDate || null;
  datePickerState.end = w.endDate || null;
  datePickerState.savedStart = datePickerState.start;
  datePickerState.savedEnd = datePickerState.end;
  renderDatePicker();

  const activeSet = new Set(Array.isArray(w.daysOfWeek) ? w.daysOfWeek : []);
  document.querySelectorAll('.day-pill').forEach(pill => {
    setDayPillState(pill, activeSet.has(pill.dataset.day));
  });

  if (chkWindowEnabled) chkWindowEnabled.checked = w.enabled !== false;
  if (removeWindowBtn) removeWindowBtn.disabled = false;
}

function renderScheduleTableRows() {
  if (!scheduleTableBody) return;
  if (scheduleWindows.length === 0) {
    scheduleTableBody.innerHTML = '<tr><td colspan="7" class="px-4 py-6 text-center font-body text-body-sm text-outline" data-design-text-token="body-sm">No schedule windows configured.</td></tr>';
    if (removeWindowBtn) removeWindowBtn.disabled = true;
    return;
  }

  scheduleTableBody.innerHTML = scheduleWindows.map(w => {
    const isSel = w.windowId === selectedScheduleId;
    const dateLabel = (w.startDate || w.endDate)
      ? `${w.startDate || 'Now'} → ${w.endDate || 'Open'}`
      : 'Always';
    const daysLabel = Array.isArray(w.daysOfWeek) && w.daysOfWeek.length > 0
      ? w.daysOfWeek.map(d => dayShortMap[d] || d).join(', ')
      : 'None';
    const enabled = w.enabled !== false;
    return `
      <tr class="schedule-row cursor-pointer ${isSel ? 'bg-primary-deep/40' : 'hover:bg-surface-container-high'}" data-window-id="${escapeHtml(w.windowId)}">
        <td class="px-4 py-3 font-label text-label-md text-on-surface" data-design-text-token="label-md">${escapeHtml(w.windowId)}</td>
        <td class="px-4 py-3 font-mono text-mono-sm text-on-surface-variant tabular-nums" data-design-text-token="mono-sm">${escapeHtml(w.startLocal)}</td>
        <td class="px-4 py-3 font-mono text-mono-sm text-on-surface-variant tabular-nums" data-design-text-token="mono-sm">${escapeHtml(w.endLocal)}</td>
        <td class="px-4 py-3 font-body text-body-sm text-on-surface-variant" data-design-text-token="body-sm">${escapeHtml(dateLabel)}</td>
        <td class="px-4 py-3 font-body text-body-sm text-on-surface-variant" data-design-text-token="body-sm">${escapeHtml(daysLabel)}</td>
        <td class="px-4 py-3 font-body text-body-sm text-on-surface-variant" data-design-text-token="body-sm">${escapeHtml(lastScheduleTzDisplay || w.timeZoneId || 'Local')}</td>
        <td class="px-4 py-3 text-right whitespace-nowrap">
          <div class="inline-flex items-center gap-2">
            <button type="button" class="toggle-window-btn px-2.5 py-1 rounded-sm ${enabled ? 'bg-success-container border border-success-border text-on-success-container' : 'bg-surface-container-high border border-outline-variant text-outline'} font-label text-label-sm" data-window-id="${escapeHtml(w.windowId)}">${enabled ? 'Enabled' : 'Disabled'}</button>
            <button type="button" class="remove-window-row-btn px-2.5 py-1 rounded-sm bg-surface-container-high border border-outline-variant text-on-surface-variant hover:text-on-surface hover:border-warning font-label text-label-sm" data-window-id="${escapeHtml(w.windowId)}">Remove</button>
          </div>
        </td>
      </tr>`;
  }).join('');

  scheduleTableBody.querySelectorAll('.schedule-row').forEach(row => {
    row.addEventListener('click', () => {
      const target = scheduleWindows.find(w => w.windowId === row.dataset.windowId);
      if (target) {
        loadWindowIntoEditor(target);
        renderScheduleTableRows();
      }
    });
  });

  scheduleTableBody.querySelectorAll('.toggle-window-btn').forEach(btn => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      const target = scheduleWindows.find(w => w.windowId === btn.dataset.windowId);
      if (!target) return;
      if (!hasWebView) {
        notify(`Would toggle ${target.windowId}`);
        return;
      }
      selectedScheduleId = target.windowId;
      sendHost('schedule.save', {
        windowId: target.windowId,
        startLocal: target.startLocal,
        endLocal: target.endLocal,
        startDate: target.startDate || null,
        endDate: target.endDate || null,
        daysOfWeek: Array.isArray(target.daysOfWeek) ? target.daysOfWeek : [],
        enabled: target.enabled === false
      });
    });
  });

  scheduleTableBody.querySelectorAll('.remove-window-row-btn').forEach(btn => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      const id = btn.dataset.windowId;
      if (!id) return;
      if (!hasWebView) {
        notify(`Would remove window: ${id}`);
        return;
      }
      sendHost('schedule.remove', { windowId: id });
    });
  });

  if (removeWindowBtn) removeWindowBtn.disabled = !selectedScheduleId;
}

function renderScheduleList(data) {
  scheduleWindows = Array.isArray(data?.items) ? data.items : [];
  lastScheduleTzDisplay = data?.timeZoneDisplayName || data?.timeZoneId || '';
  const tzText = document.getElementById('timeZoneText');
  if (tzText && lastScheduleTzDisplay) tzText.textContent = lastScheduleTzDisplay;

  const enabledCount = scheduleWindows.filter(w => w.enabled !== false).length;
  const badge = document.getElementById('scheduleCountBadge');
  if (badge) badge.textContent = `${enabledCount} enabled window${enabledCount === 1 ? '' : 's'}`;
  if (healthWindowsCount) healthWindowsCount.textContent = `${scheduleWindows.length} configured`;
  if (quickScheduleSubtitle) quickScheduleSubtitle.textContent = `${scheduleWindows.length} local enforcement window${scheduleWindows.length === 1 ? '' : 's'}`;

  if (pendingSaveWindowId && scheduleWindows.some(w => w.windowId === pendingSaveWindowId)) {
    const savedId = pendingSaveWindowId;
    pendingSaveWindowId = null;
    selectedScheduleId = savedId;
    setScheduleFormStatus(`Saved window "${savedId}" — now listed in Configured windows above.`, 'success');
  }

  if (scheduleWindows.length === 0) {
    selectedScheduleId = null;
    renderScheduleTableRows();
    return;
  }

  if (!selectedScheduleId || !scheduleWindows.some(w => w.windowId === selectedScheduleId)) {
    selectedScheduleId = scheduleWindows[0].windowId;
  }

  renderScheduleTableRows();
  const active = scheduleWindows.find(w => w.windowId === selectedScheduleId);
  if (active) loadWindowIntoEditor(active);
}

if (windowIdInput) {
  windowIdInput.addEventListener('input', () => {
    const val = windowIdInput.value.trim();
    if (selectedWindowLabel) {
      selectedWindowLabel.textContent = val ? `Editing window: ${val}` : 'New window';
    }
  });
}

if (newWindowBtn) {
  newWindowBtn.addEventListener('click', () => {
    resetWindowEditor();
    renderScheduleTableRows();
  });
}

function normalizeIsoDateOrNull(val) {
  if (!val) return null;
  const s = String(val).trim();
  return /^\d{4}-\d{2}-\d{2}$/.test(s) ? s : null;
}

if (saveWindowBtn) {
  saveWindowBtn.addEventListener('click', () => {
    // Sync from direct time inputs right before saving in case an input event hasn't flushed
    if (startTimeInput) {
      const m = /^([01]\d|2[0-3]):([0-5]\d)$/.exec(String(startTimeInput.value || '').trim());
      if (m) {
        pickerState.start.hour = parseInt(m[1], 10);
        pickerState.start.minute = parseInt(m[2], 10);
      }
    }
    if (endTimeInput) {
      const m = /^([01]\d|2[0-3]):([0-5]\d)$/.exec(String(endTimeInput.value || '').trim());
      if (m) {
        pickerState.end.hour = parseInt(m[1], 10);
        pickerState.end.minute = parseInt(m[2], 10);
      }
    }

    const startLocal = formatHm(pickerState.start);
    const endLocal = formatHm(pickerState.end);
    if (startLocal === endLocal) {
      const msg = 'Start time and End time cannot be identical.';
      setScheduleFormStatus(msg, 'warning');
      notify(msg, 'warning');
      return;
    }

    let id = windowIdInput ? windowIdInput.value.trim() : '';
    let autoGenerated = false;
    if (!id) {
      id = generateWindowId(startLocal, endLocal);
      autoGenerated = true;
      if (windowIdInput) windowIdInput.value = id;
      if (selectedWindowLabel) selectedWindowLabel.textContent = `Editing window: ${id}`;
    }

    const daysOfWeek = getSelectedDays();
    if (daysOfWeek.length === 0) {
      const msg = 'Select at least one day of the week.';
      setScheduleFormStatus(msg, 'warning');
      notify(msg, 'warning');
      return;
    }

    let startDate = normalizeIsoDateOrNull(datePickerState.start);
    let endDate = normalizeIsoDateOrNull(datePickerState.end);
    if (startDate && endDate && endDate < startDate) {
      const tmp = startDate;
      startDate = endDate;
      endDate = tmp;
    }

    if (!hasWebView) {
      const msg = `Preview mode: window "${id}" (${startLocal} → ${endLocal}) validated.`;
      setScheduleFormStatus(msg, 'info');
      notify(msg);
      return;
    }

    pickerState.start.savedHour = pickerState.start.hour;
    pickerState.start.savedMinute = pickerState.start.minute;
    pickerState.end.savedHour = pickerState.end.hour;
    pickerState.end.savedMinute = pickerState.end.minute;
    selectedScheduleId = id;
    pendingSaveWindowId = id;
    const msg = autoGenerated
      ? `Saving window "${id}" (auto-named, ${startLocal} → ${endLocal})…`
      : `Saving window "${id}" (${startLocal} → ${endLocal})…`;
    setScheduleFormStatus(msg, 'info');
    sendHost('schedule.save', {
      windowId: id,
      startLocal,
      endLocal,
      startDate,
      endDate,
      daysOfWeek,
      enabled: chkWindowEnabled ? chkWindowEnabled.checked : true
    });
  });
}

if (removeWindowBtn) {
  removeWindowBtn.addEventListener('click', () => {
    const id = (windowIdInput && windowIdInput.value.trim()) || selectedScheduleId;
    if (!id) {
      notify('Select a schedule window to remove', 'warning');
      return;
    }
    if (!hasWebView) {
      notify('Removing windows requires the Windows desktop app');
      return;
    }
    sendHost('schedule.remove', { windowId: id });
  });
}

// Settings
const chkStartup = document.getElementById('chk-startup');
const startupSwitch = document.getElementById('startupSwitch');
const startupTrack = document.getElementById('startupTrack');
const inputThreshold = document.getElementById('input-threshold');
const inputConfirmCount = document.getElementById('input-confirm-count');
const inputGraceMs = document.getElementById('input-grace-ms');
const inputFrameAge = document.getElementById('input-frame-age');
const inputQueueCap = document.getElementById('input-queue-cap');
const inputCpuThreads = document.getElementById('input-cpu-threads');
const inputAuditDays = document.getElementById('input-audit-days');
const inputAuditMax = document.getElementById('input-audit-max');
const inputManifest = document.getElementById('input-manifest');
const cooldownTableBody = document.getElementById('cooldownTableBody');

let selectedPendingId = null;

// Internationalization (English / Persian RTL)
const I18N = {
  en: {
    tabDashboard: 'Dashboard',
    tabTargets: 'Targets',
    tabSchedule: 'Schedule',
    tabSettings: 'Settings',
    statusHeading: 'Status & Health',
    statusSub: 'Overview of protection, capture and model readiness.',
    localBadge: 'Local processing · No cloud inference',
    scheduleHeading: 'Protection Schedule',
    saveWindow: 'Save Window',
    removeWindow: 'Remove Selected Window',
    removeTarget: 'Remove Selected Target',
    savedTargetsHeading: 'Saved target policies',
    configuredWindowsHeading: 'Configured windows',
    detectionHeading: 'Detection & processing',
    auditModelHeading: 'Audit & model',
    startupLabel: 'Start with Windows (current user)',
    saveSettings: 'Save Settings',
    resetDefaults: 'Reset defaults',
    refreshPending: 'Refresh Pending',
    lockInfo: 'Lock Info',
    languageLabel: 'Language / زبان',
    languageSub: 'Display language & direction (LTR / RTL)',
    langChanged: 'Language set to English'
  },
  fa: {
    tabDashboard: 'داشبورد',
    tabTargets: 'برنامه‌های هدف',
    tabSchedule: 'زمان‌بندی',
    tabSettings: 'تنظیمات',
    statusHeading: 'وضعیت و سلامت',
    statusSub: 'نمای کلی محافظت، تصویربرداری و آمادگی مدل.',
    localBadge: 'پردازش محلی · بدون فضای ابری',
    scheduleHeading: 'زمان‌بندی محافظت',
    saveWindow: 'ذخیره بازه',
    removeWindow: 'حذف بازه انتخاب‌شده',
    removeTarget: 'حذف برنامه انتخاب‌شده',
    savedTargetsHeading: 'سیاست‌های هدف ذخیره‌شده',
    configuredWindowsHeading: 'بازه‌های پیکربندی‌شده',
    detectionHeading: 'تشخیص و پردازش',
    auditModelHeading: 'گزارش و مدل',
    startupLabel: 'اجرا هنگام ورود به ویندوز',
    saveSettings: 'ذخیره تنظیمات',
    resetDefaults: 'بازنشانی پیش‌فرض',
    refreshPending: 'بروزرسانی صف',
    lockInfo: 'اطلاعات قفل',
    languageLabel: 'زبان / Language',
    languageSub: 'زبان نمایش و جهت صفحه (چپ‌به‌راست / راست‌به‌چپ)',
    langChanged: 'زبان به فارسی تغییر کرد'
  }
};

let currentLanguage = 'en';
const selectLanguage = document.getElementById('select-language');

function applyLanguage(lang) {
  const normalized = String(lang || '').trim().toLowerCase() === 'fa' ? 'fa' : 'en';
  currentLanguage = normalized;
  document.documentElement.lang = normalized;
  document.documentElement.dir = normalized === 'fa' ? 'rtl' : 'ltr';
  if (selectLanguage && selectLanguage.value !== normalized) {
    selectLanguage.value = normalized;
  }
  const dict = I18N[normalized] || I18N.en;
  document.querySelectorAll('[data-i18n]').forEach(el => {
    const key = el.getAttribute('data-i18n');
    if (key && dict[key]) {
      el.textContent = dict[key];
    }
  });
}

if (selectLanguage) {
  selectLanguage.addEventListener('change', () => {
    const nextLang = selectLanguage.value === 'fa' ? 'fa' : 'en';
    applyLanguage(nextLang);
    const dict = I18N[nextLang] || I18N.en;
    if (hasWebView) {
      sendHost('settings.save', { language: nextLang });
    } else {
      notify(dict.langChanged);
    }
  });
}


function setStartupToggleVisual(enabled) {
  if (chkStartup) chkStartup.checked = !!enabled;
  if (startupSwitch) startupSwitch.setAttribute('aria-checked', String(!!enabled));
  if (startupTrack) {
    startupTrack.className = enabled
      ? 'toggle-track relative inline-flex items-center w-11 h-6 rounded-full bg-primary border border-primary-bright p-0.5'
      : 'toggle-track relative inline-flex items-center w-11 h-6 rounded-full bg-surface-container-highest border border-outline-variant p-0.5';
  }
}

function updateDetectionLockUi(locked) {
  const lockBadgeText = document.getElementById('lockBadgeText');
  if (lockBadgeText && hasWebView) {
    lockBadgeText.textContent = locked ? 'Locked · Active window/monitoring' : 'Unlocked · Local configuration';
  }
  const controls = [
    inputThreshold,
    inputConfirmCount,
    inputGraceMs,
    inputFrameAge,
    inputQueueCap,
    inputCpuThreads,
    inputManifest,
    document.getElementById('reverifyBtn'),
    document.getElementById('resetDefaultsBtn')
  ];
  controls.forEach(el => {
    if (!el) return;
    el.disabled = !!locked;
    el.classList.toggle('opacity-60', !!locked);
    el.classList.toggle('cursor-not-allowed', !!locked);
  });
}

function renderSettingsData(data) {
  if (!data) return;
  if (inputThreshold && typeof data.positiveThreshold === 'number') inputThreshold.value = data.positiveThreshold.toFixed(2);
  if (inputConfirmCount && typeof data.confirmationCount === 'number') inputConfirmCount.value = String(data.confirmationCount);
  if (inputGraceMs && typeof data.gracePeriodMs === 'number') inputGraceMs.value = String(data.gracePeriodMs);
  if (inputFrameAge && typeof data.maxFrameAgeMs === 'number') inputFrameAge.value = String(data.maxFrameAgeMs);
  if (inputQueueCap && typeof data.queueCapacity === 'number') inputQueueCap.value = String(data.queueCapacity);
  if (inputCpuThreads && typeof data.cpuThreadLimit === 'number') inputCpuThreads.value = String(data.cpuThreadLimit);
  if (inputAuditDays && typeof data.auditRetentionDays === 'number') inputAuditDays.value = String(data.auditRetentionDays);
  if (inputAuditMax && typeof data.auditMaxEntries === 'number') inputAuditMax.value = String(data.auditMaxEntries);
  if (inputManifest && typeof data.modelManifestPath === 'string') inputManifest.value = data.modelManifestPath;
  setStartupToggleVisual(!!data.startWithWindows);
  if (typeof data.language === 'string') applyLanguage(data.language);

  const modelStatusTitle = document.getElementById('modelStatusTitle');
  const modelStatusDesc = document.getElementById('modelStatusDesc');
  const modelStatusBanner = document.getElementById('modelStatusBanner');
  const modelStatusDot = document.getElementById('modelStatusDot');
  const modelStatusChip = document.getElementById('modelStatusChip');
  if (modelStatusTitle && modelStatusDesc && modelStatusBanner) {
    const ready = !!data.modelReady;
    modelStatusTitle.textContent = ready ? 'Verified · Ready' : 'Not Ready · Fail-Closed';
    modelStatusDesc.textContent = `${data.modelSource === 'configured' ? 'Custom manifest' : 'Bundled model'} · ${data.modelStatusReason || 'unknown'}`;
    modelStatusBanner.className = ready
      ? 'flex flex-wrap items-center justify-between gap-3 rounded-md bg-success-container border border-success-border px-4 py-3 text-on-success-container'
      : 'flex flex-wrap items-center justify-between gap-3 rounded-md bg-warning-container border border-warning-border px-4 py-3 text-on-warning-container';
    if (modelStatusDot) modelStatusDot.className = `w-2.5 h-2.5 rounded-full shrink-0 ${ready ? 'bg-success' : 'bg-warning'}`;
    if (modelStatusChip) {
      modelStatusChip.textContent = ready ? 'ONNX OK' : 'CHECK';
      modelStatusChip.className = `px-2.5 py-1 rounded-sm bg-surface-container-lowest/40 border ${ready ? 'border-success-border' : 'border-warning-border'} font-mono text-mono-sm`;
    }
  }

  updateDetectionLockUi(!!data.detectionSettingsLocked);
}

function renderPendingList(data) {
  const items = Array.isArray(data?.items) ? data.items : [];
  if (!cooldownTableBody) return;
  if (items.length === 0) {
    selectedPendingId = null;
    cooldownTableBody.innerHTML = '<tr><td colspan="6" class="px-4 py-6 text-center font-body text-body-sm text-outline" data-design-text-token="body-sm">No pending cooldown requests.</td></tr>';
    return;
  }
  if (!selectedPendingId || !items.some(i => i.requestId === selectedPendingId)) {
    selectedPendingId = items[0].requestId;
  }

  cooldownTableBody.innerHTML = items.map(item => {
    const isSel = item.requestId === selectedPendingId;
    return `
      <tr class="pending-row cursor-pointer ${isSel ? 'bg-primary-deep/40' : 'hover:bg-surface-container-high'}" data-request-id="${escapeHtml(item.requestId)}">
        <td class="px-4 py-3 font-mono text-mono-sm text-on-surface-variant" data-design-text-token="mono-sm">${escapeHtml(item.requestId)}</td>
        <td class="px-4 py-3 font-label text-label-sm text-on-surface" data-design-text-token="label-sm">${escapeHtml(item.action)}</td>
        <td class="px-4 py-3 font-mono text-mono-sm text-on-surface-variant" data-design-text-token="mono-sm">${escapeHtml(item.targetId || '—')}</td>
        <td class="px-4 py-3 font-mono text-mono-sm text-on-surface-variant" data-design-text-token="mono-sm">${escapeHtml(item.requestedUtc || '')}</td>
        <td class="px-4 py-3 font-mono text-mono-sm text-on-surface-variant" data-design-text-token="mono-sm">${escapeHtml(item.eligibleUtc || '')}</td>
        <td class="px-4 py-3 font-label text-label-sm ${item.isReady ? 'text-success' : 'text-warning'}" data-design-text-token="label-sm">${escapeHtml(item.status || (item.isReady ? 'Ready' : 'Pending'))}</td>
      </tr>`;
  }).join('');

  cooldownTableBody.querySelectorAll('.pending-row').forEach(row => {
    row.addEventListener('click', () => {
      selectedPendingId = row.dataset.requestId;
      cooldownTableBody.querySelectorAll('.pending-row').forEach(r => {
        r.className = r.dataset.requestId === selectedPendingId
          ? 'pending-row cursor-pointer bg-primary-deep/40'
          : 'pending-row cursor-pointer hover:bg-surface-container-high';
      });
    });
  });
}

function renderDiagnosticsStatus(data) {
  if (!data) return;
  const adbHeaderBadge = document.getElementById('adbHeaderBadge');
  const adbBridgeStatus = document.getElementById('adbBridgeStatus');
  const adbLockPolicy = document.getElementById('adbLockPolicy');
  const adbHeartbeatText = document.getElementById('adbHeartbeatText');

  if (adbHeaderBadge) adbHeaderBadge.textContent = data.tamperValid ? 'Local · Ready' : 'Local · Check';
  if (adbBridgeStatus) {
    adbBridgeStatus.textContent = data.localOnly ? '127.0.0.1 · Local only (no cloud)' : 'Unavailable';
    adbBridgeStatus.className = `font-mono text-mono-sm ${data.localOnly ? 'text-success' : 'text-warning'}`;
  }
  if (adbLockPolicy) {
    adbLockPolicy.textContent = data.tamperValid
      ? `Tamper Guard · ${data.tamperReason || 'valid'}`
      : `Tamper Guard · ${data.tamperReason || 'unavailable'}`;
  }
  if (adbHeartbeatText) {
    adbHeartbeatText.textContent = data.heartbeatStatus || 'No heartbeat yet';
  }
}

if (startupSwitch) {
  startupSwitch.addEventListener('click', () => {
    const next = chkStartup ? !chkStartup.checked : false;
    setStartupToggleVisual(next);
    notify(`Start with Windows ${next ? 'enabled' : 'disabled'} (click Save Settings to apply)`);
  });
}

const adbToggleBtn = document.getElementById('adbToggleBtn');
const adbCollapse = document.getElementById('adbCollapse');
const adbChevron = document.getElementById('adbChevron');
if (adbToggleBtn && adbCollapse && adbChevron) {
  adbToggleBtn.addEventListener('click', () => {
    const next = adbCollapse.dataset.open === 'true' ? 'false' : 'true';
    adbCollapse.dataset.open = next;
    adbChevron.dataset.open = next;
    adbToggleBtn.setAttribute('aria-expanded', next);
    if (next === 'true' && hasWebView) {
      sendHost('diagnostics.check');
    }
  });
}

const runAdbCheckBtn = document.getElementById('runAdbCheckBtn');
if (runAdbCheckBtn) {
  runAdbCheckBtn.addEventListener('click', () => {
    if (hasWebView) {
      sendHost('diagnostics.check');
      notify('Diagnostics checked');
    } else {
      const hb = document.getElementById('adbHeartbeatText');
      if (hb) hb.textContent = 'Preview mode · local only';
      notify('Local diagnostics checked in preview');
    }
  });
}

const unlockModal = document.getElementById('unlockModal');
let modalCloseTimer = null;
function openModal() {
  if (!unlockModal) return;
  clearTimeout(modalCloseTimer);
  unlockModal.hidden = false;
  unlockModal.dataset.state = 'open';
}
function closeModal() {
  if (!unlockModal || unlockModal.hidden || unlockModal.dataset.state === 'closing') return;
  unlockModal.dataset.state = 'closing';
  modalCloseTimer = setTimeout(() => { unlockModal.hidden = true; unlockModal.dataset.state = 'closed'; }, 160);
}
const openUnlockModalBtn = document.getElementById('openUnlockModalBtn');
const closeUnlockModalX = document.getElementById('closeUnlockModalX');
const cancelUnlockBtn = document.getElementById('cancelUnlockBtn');
const confirmUnlockBtn = document.getElementById('confirmUnlockBtn');
if (openUnlockModalBtn) openUnlockModalBtn.addEventListener('click', openModal);
if (closeUnlockModalX) closeUnlockModalX.addEventListener('click', closeModal);
if (cancelUnlockBtn) cancelUnlockBtn.addEventListener('click', closeModal);
if (unlockModal) unlockModal.addEventListener('click', (e) => { if (e.target === unlockModal) closeModal(); });
document.addEventListener('keydown', (e) => { if (e.key === 'Escape' && unlockModal && !unlockModal.hidden) closeModal(); });
if (confirmUnlockBtn) {
  confirmUnlockBtn.addEventListener('click', () => {
    if (hasWebView) {
      sendHost('state.refresh');
      sendHost('settings.get');
      sendHost('pending.list');
    }
    closeModal();
    notify('Lock state refreshed');
  });
}

function parseValidatedNumber(inputEl, label, { integer = false, min = -Infinity, max = Infinity } = {}) {
  const raw = inputEl ? String(inputEl.value ?? '').trim() : '';
  if (!raw) {
    return { ok: false, error: `${label} cannot be blank.` };
  }
  const num = Number(raw);
  if (!Number.isFinite(num)) {
    return { ok: false, error: `${label} must be a valid number.` };
  }
  if (integer && !Number.isInteger(num)) {
    return { ok: false, error: `${label} must be a whole number.` };
  }
  if (num < min || num > max) {
    return { ok: false, error: `${label} must be between ${min} and ${max}.` };
  }
  return { ok: true, value: num };
}

const saveSettingsBtn = document.getElementById('saveSettingsBtn');
if (saveSettingsBtn) {
  saveSettingsBtn.addEventListener('click', () => {
    const checks = [
      ['positiveThreshold', parseValidatedNumber(inputThreshold, 'Positive threshold', { min: 0.05, max: 1.0 })],
      ['confirmationCount', parseValidatedNumber(inputConfirmCount, 'Confirmation count', { integer: true, min: 1, max: 20 })],
      ['gracePeriodMs', parseValidatedNumber(inputGraceMs, 'Grace period (ms)', { integer: true, min: 0, max: 60000 })],
      ['maxFrameAgeMs', parseValidatedNumber(inputFrameAge, 'Maximum frame age (ms)', { integer: true, min: 500, max: 60000 })],
      ['queueCapacity', parseValidatedNumber(inputQueueCap, 'Queue capacity', { integer: true, min: 1, max: 32 })],
      ['cpuThreadLimit', parseValidatedNumber(inputCpuThreads, 'CPU thread limit', { integer: true, min: 1, max: 16 })],
      ['auditRetentionDays', parseValidatedNumber(inputAuditDays, 'Audit retention (days)', { integer: true, min: 1, max: 365 })],
      ['auditMaxEntries', parseValidatedNumber(inputAuditMax, 'Audit max entries', { integer: true, min: 100, max: 100000 })]
    ];

    const payload = {
      modelManifestPath: inputManifest ? inputManifest.value.trim() : '',
      startWithWindows: chkStartup ? chkStartup.checked : false,
      language: selectLanguage ? (selectLanguage.value === 'fa' ? 'fa' : 'en') : currentLanguage
    };

    for (const [key, result] of checks) {
      if (!result.ok) {
        notify(result.error, 'error');
        return;
      }
      payload[key] = result.value;
    }

    if (hasWebView) {
      sendHost('settings.save', payload);
    } else {
      notify(`Settings saved in preview (threshold ${payload.positiveThreshold.toFixed(2)})`);
    }
  });
}

const reverifyBtn = document.getElementById('reverifyBtn');
if (reverifyBtn) {
  reverifyBtn.addEventListener('click', () => {
    const customPath = inputManifest ? inputManifest.value.trim() : '';
    if (hasWebView) {
      sendHost('settings.reverifyModel', { modelManifestPath: customPath });
    } else {
      notify('Model re-verification requires the Windows desktop app');
    }
  });
}

const resetDefaultsBtn = document.getElementById('resetDefaultsBtn');
if (resetDefaultsBtn) {
  resetDefaultsBtn.addEventListener('click', () => {
    if (inputThreshold) inputThreshold.value = '0.50';
    if (inputConfirmCount) inputConfirmCount.value = '3';
    if (inputGraceMs) inputGraceMs.value = '3000';
    if (inputFrameAge) inputFrameAge.value = '5000';
    if (inputQueueCap) inputQueueCap.value = '4';
    if (inputCpuThreads) inputCpuThreads.value = '2';
    notify('Detection & processing values reset to defaults (0.50 threshold)');
  });
}

const refreshPendingBtn = document.getElementById('refreshPendingBtn');
if (refreshPendingBtn) {
  refreshPendingBtn.addEventListener('click', () => {
    if (hasWebView) sendHost('pending.list');
    else notify('Pending cooldown queue refreshed (preview)');
  });
}

const cancelSelectedBtn = document.getElementById('cancelSelectedBtn');
if (cancelSelectedBtn) {
  cancelSelectedBtn.addEventListener('click', () => {
    if (!hasWebView) { notify('No pending cooldown request selected (preview)'); return; }
    if (!selectedPendingId) { notify('Select a pending cooldown request first', 'warning'); return; }
    sendHost('pending.cancel', { requestId: selectedPendingId });
  });
}

const applyReadyBtn = document.getElementById('applyReadyBtn');
if (applyReadyBtn) {
  applyReadyBtn.addEventListener('click', () => {
    if (!hasWebView) { notify('No cooldown request is ready to apply (preview)'); return; }
    if (!selectedPendingId) { notify('Select a ready cooldown request first', 'warning'); return; }
    sendHost('pending.apply', { requestId: selectedPendingId });
  });
}

// Inbound host messages
if (hasWebView) {
  window.chrome.webview.addEventListener('message', (event) => {
    const msg = event.data;
    if (!msg || !msg.type) return;
    switch (msg.type) {
      case 'state.snapshot':
        renderStateSnapshot(msg.payload);
        break;
      case 'monitoring.snapshot':
        renderMonitoringSnapshot(msg.payload);
        break;
      case 'monitoring.singleCheck':
        if (msg.payload?.output) appendLogEntry(msg.payload.output);
        if (msg.payload?.action) {
          notify(`Single check: ${msg.payload.action} (${msg.payload.reason || 'ok'})`);
        }
        break;
      case 'targets.list':
        renderSavedTargets(msg.payload?.items);
        break;
      case 'targets.discovered':
        renderDiscoveredApps(msg.payload?.items, msg.payload?.mode);
        break;
      case 'targets.browsed':
        if (msg.payload && !msg.payload.cancelled && msg.payload.executablePath) {
          discoveredItems.unshift({
            displayName: msg.payload.displayName || msg.payload.executablePath,
            executablePath: msg.payload.executablePath,
            processId: 0,
            windowCount: 0,
            instanceCount: 0
          });
          selectedDiscoveredIndex = 0;
          renderDiscoveredApps(discoveredItems, discoverMode);
          notify(`Selected executable: ${msg.payload.displayName || msg.payload.executablePath}`);
        }
        break;
      case 'targets.resetSingleTerminate':
        if (chkSingleTerminate) chkSingleTerminate.checked = !!msg.payload?.checkedState;
        break;
      case 'schedule.list':
        renderScheduleList(msg.payload);
        break;
      case 'settings.data':
        renderSettingsData(msg.payload);
        break;
      case 'pending.list':
        renderPendingList(msg.payload);
        break;
      case 'diagnostics.status':
        renderDiagnosticsStatus(msg.payload);
        break;
      case 'toast':
        if (msg.payload?.message) {
          const lvl = msg.payload.level || 'info';
          notify(msg.payload.message, lvl);
          if (pendingSaveWindowId && (lvl === 'error' || lvl === 'warning')) {
            setScheduleFormStatus(msg.payload.message, lvl);
            pendingSaveWindowId = null;
          }
        }
        break;
    }
  });

  sendHost('ready');
}
