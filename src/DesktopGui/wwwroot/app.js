// WebView2 bridge helper (gracefully falls back to standalone browser preview)
const hasWebView = !!(window.chrome && window.chrome.webview);

function sendHost(type, payload) {
  if (!hasWebView) return false;
  try {
    window.chrome.webview.postMessage({ type, ...(payload || {}) });
    return true;
  } catch (err) {
    notify(`Bridge error: ${err.message}`);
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

// Unified Tab Router
const tabOrder = ['dashboard', 'targets', 'schedule', 'settings'];
function switchTab(name) {
  tabOrder.forEach(t => {
    const btn = document.getElementById(`tab-${t}`);
    const panel = document.getElementById(`panel-${t}`);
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
    if (name === 'targets') {
      sendHost('targets.list');
      requestDiscover();
    } else if (name === 'schedule') {
      sendHost('schedule.list');
    } else if (name === 'settings') {
      sendHost('settings.get');
      sendHost('pending.list');
    }
  }
}

// Dashboard refs
const heroCard = document.getElementById('heroCard');
const pauseBtn = document.getElementById('pauseBtn');
const pauseBtnText = document.getElementById('pauseBtnText');
const refreshStatusBtn = document.getElementById('refreshStatusBtn');
const runSingleCheckBtn = document.getElementById('runSingleCheckBtn');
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

let isPaused = false;
let lastTickCount = 0;
let lastHealthOverall = 'Healthy';
let lastStateSnapshot = null;
let progressVal = 68;

function applyHeroVisualState(mode, titleText, descText, statusText, headerText, loopVal, loopNote, footerText) {
  const isActive = mode === 'active';
  const isFailClosed = mode === 'fail-closed';

  shieldActive.hidden = !isActive;
  shieldStopped.hidden = isActive;

  heroCard.classList.remove('hero-card-pop');
  void heroCard.offsetWidth;
  heroCard.classList.add('hero-card-pop');

  heroDesc.classList.remove('hero-desc-swap');
  void heroDesc.offsetWidth;
  heroDesc.classList.add('hero-desc-swap');

  pauseBtnText.textContent = isActive || isFailClosed ? 'Pause Monitoring' : 'Resume Monitoring';
  heroTitle.textContent = titleText;
  heroDesc.textContent = descText;
  heroStatusText.textContent = statusText;
  headerStatusText.textContent = headerText;
  statLoopValue.textContent = loopVal;
  statLoopNote.textContent = loopNote;
  footerStatus.textContent = footerText;

  if (isActive) {
    heroCard.className = 'hero-card-transition hero-card-pop h-full lg:col-span-7 bg-gradient-to-br from-surface-container-highest to-surface-container border border-outline-variant rounded-xl p-5 flex flex-col justify-between gap-5';
    heroStatusPill.className = 'hero-card-transition inline-flex items-center self-start gap-2 bg-success-container border border-success-border text-on-success-container rounded-full px-3 py-1';
    heroStatusDot.className = 'hero-card-transition w-2 h-2 rounded-full bg-success';
    headerStatusPill.className = 'inline-flex items-center gap-2 px-3 py-1.5 rounded-full bg-success-container border border-success-border text-on-success-container';
    headerStatusDot.className = 'w-2 h-2 rounded-full bg-success';
    statLoopNote.className = 'font-body text-body-sm text-success tabular-nums';
    footerDot.className = 'w-2 h-2 rounded-full bg-success';
  } else {
    heroCard.className = 'hero-card-transition hero-card-pop h-full lg:col-span-7 bg-gradient-to-br from-surface-container-highest to-surface-container border border-warning-border rounded-xl p-5 flex flex-col justify-between gap-5';
    heroStatusPill.className = 'hero-card-transition inline-flex items-center self-start gap-2 bg-warning-container border border-warning-border text-on-warning-container rounded-full px-3 py-1';
    heroStatusDot.className = 'hero-card-transition w-2 h-2 rounded-full bg-warning';
    headerStatusPill.className = 'inline-flex items-center gap-2 px-3 py-1.5 rounded-full bg-warning-container border border-warning-border text-on-warning-container';
    headerStatusDot.className = 'w-2 h-2 rounded-full bg-warning';
    statLoopNote.className = 'font-body text-body-sm text-warning tabular-nums';
    footerDot.className = 'w-2 h-2 rounded-full bg-warning';
  }
}

function renderStateSnapshot(snap) {
  if (!snap) return;
  lastStateSnapshot = snap;

  const running = !!snap.monitoringRunning;
  const modelReady = !!snap.modelReady;
  const scheduleActive = !!snap.scheduleActive;
  const targetCount = Number(snap.targetCount ?? 0);
  const windowCount = Number(snap.scheduleWindowCount ?? 0);
  const adapterName = snap.captureAdapter || 'Win32WindowCaptureAdapter';
  const shortAdapter = adapterName.includes('Win32') ? 'Win32' : adapterName.replace(/Adapter.*$/, '') || 'Stub';

  isPaused = !running;

  statTargetsValue.textContent = String(targetCount);
  statCaptureValue.textContent = shortAdapter;
  statCaptureNote.textContent = snap.allowWholeDesktopFallback ? 'Fallback allowed' : 'Window capture only';

  statModelValue.textContent = modelReady ? 'Ready' : 'Fail-Closed';
  statModelValue.className = modelReady
    ? 'font-headline text-headline-md text-success'
    : 'font-headline text-headline-md text-warning';
  statModelNote.textContent = `${snap.modelSource === 'configured' ? 'Custom' : 'Bundled'} · ${snap.modelStatusReason || 'unknown'}`;

  healthScheduleState.textContent = `${scheduleActive ? 'Active' : 'Inactive'} · ${snap.scheduleReasonCode || 'unknown'}`;
  healthScheduleState.className = scheduleActive
    ? 'font-label text-label-md text-success'
    : 'font-label text-label-md text-warning';
  healthActiveWindow.textContent = snap.activeWindowId || 'None';
  healthCaptureAdapter.textContent = adapterName;
  healthDesktopFallback.textContent = snap.allowWholeDesktopFallback ? 'True' : 'False';
  healthDesktopFallback.className = snap.allowWholeDesktopFallback
    ? 'font-label text-label-md text-warning'
    : 'font-label text-label-md text-success';
  healthWindowsCount.textContent = `${windowCount} configured`;
  if (healthTimeZone) {
    healthTimeZone.textContent = snap.timeZoneDisplayName || snap.timeZoneId || 'System local';
  }

  quickTargetsSubtitle.textContent = `${targetCount} saved target${targetCount === 1 ? '' : 's'} · Manage target policies`;
  quickScheduleSubtitle.textContent = `${windowCount} local enforcement window${windowCount === 1 ? '' : 's'}`;

  const tzText = document.getElementById('timeZoneText');
  if (tzText && snap.timeZoneDisplayName) {
    tzText.textContent = snap.timeZoneDisplayName;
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
      'Monitoring loop is paused. Selected applications are not being checked until you resume.',
      'Monitoring loop · Paused',
      'Monitoring Paused',
      'Paused',
      'Standby · manual pause',
      'Monitoring loop: Paused'
    );
  }

  if (scheduleActive && snap.activeWindowId) {
    timedLockCard.hidden = false;
    timedLockCard.classList.remove('timed-lock-enter');
    void timedLockCard.offsetWidth;
    timedLockCard.classList.add('timed-lock-enter');
    if (timedLockLabel) {
      timedLockLabel.textContent = `Active timed lock · ${snap.activeWindowId}`;
    }
    lockProgressFill.style.width = `${progressVal}%`;
    lockProgressText.textContent = `${progressVal}%`;
  } else if (running && hasWebView) {
    timedLockCard.hidden = true;
  } else if (!running) {
    timedLockCard.hidden = true;
  }

  const nowTime = new Date().toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' });
  if (footerLastRefresh) {
    footerLastRefresh.textContent = `· Last refresh: ${nowTime}`;
  }

  updateDetectionLockUi(!!snap.detectionSettingsLocked);
}

function renderMonitoringSnapshot(snap) {
  if (!snap) return;
  lastTickCount = Number(snap.tickCount ?? lastTickCount);
  lastHealthOverall = snap.healthOverall || 'Healthy';

  if (snap.isRunning) {
    statLoopNote.textContent = `${lastHealthOverall} · ${lastTickCount} tick${lastTickCount === 1 ? '' : 's'}`;
    heroStatusText.textContent = `Monitoring loop · ${snap.statusLabel || `Active-${lastHealthOverall}`}`;
    footerStatus.textContent = `Monitoring loop: ${snap.statusLabel || `Active-${lastHealthOverall}`}`;
  }
  const nowTime = new Date().toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' });
  if (footerLastRefresh) {
    footerLastRefresh.textContent = `· Last tick: ${nowTime}`;
  }
}

function refreshWithProgress() {
  if (hasWebView) {
    sendHost('state.refresh');
    notify('Refreshing protection status…');
    return;
  }
  progressVal = progressVal >= 96 ? 42 : progressVal + 12;
  lockProgressFill.style.width = progressVal + '%';
  lockProgressText.textContent = progressVal + '%';
  notify('Status refreshed in this preview');
}

pauseBtn.addEventListener('click', () => {
  if (hasWebView) {
    if (isPaused) {
      sendHost('monitoring.start');
      notify('Starting monitoring…');
    } else {
      sendHost('monitoring.pause');
    }
    return;
  }

  isPaused = !isPaused;
  if (isPaused) {
    applyHeroVisualState(
      'paused',
      'Protection is paused',
      'Monitoring loop is paused. Selected applications are not being checked until you resume.',
      'Monitoring loop · Paused',
      'Monitoring Paused',
      'Paused',
      'Standby · manual pause',
      'Monitoring loop: Paused'
    );
    timedLockCard.hidden = true;
    notify('Monitoring paused in this preview');
  } else {
    applyHeroVisualState(
      'active',
      'Protection is running',
      'The monitoring loop is healthy. Only selected applications are checked while they are actively in use.',
      'Monitoring loop · Active-Healthy',
      'Monitoring Active',
      'Active',
      'Healthy · 5 ticks',
      'Monitoring loop: Active-Healthy'
    );
    timedLockCard.hidden = false;
    timedLockCard.classList.remove('timed-lock-enter');
    void timedLockCard.offsetWidth;
    timedLockCard.classList.add('timed-lock-enter');
    notify('Monitoring resumed in this preview');
  }
});

if (refreshStatusBtn) {
  refreshStatusBtn.addEventListener('click', refreshWithProgress);
}

if (runSingleCheckBtn) {
  runSingleCheckBtn.addEventListener('click', () => {
    if (hasWebView) {
      sendHost('monitoring.runSingleCheck');
      notify('Running single check…');
    } else {
      notify('Single check requested in this preview');
    }
  });
}

// Targets
const checkSvg = '<svg width="14" height="14" viewBox="0 0 16 16" aria-hidden="true"><path class="check-path" d="M3.2 8.4l3.1 3.2 6.5-7" fill="none" stroke="#ffffff" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"></path></svg>';

let discoverMode = 'running';
let discoveredItems = [];
let selectedDiscoveredIndex = -1;
let selectedSavedPolicyId = null;

const appsTableBody = document.getElementById('appsTableBody');
const savedTargetsTableBody = document.getElementById('savedTargetsTableBody');
const chkOnlyWithWindows = document.getElementById('chkOnlyWithWindows');
const chkSingleTerminate = document.getElementById('chkSingleTerminate');
const inputSigner = document.getElementById('inputSigner');
const browseExeBtn = document.getElementById('browseExeBtn');
const addTargetBtn = document.getElementById('addTargetBtn');
const removeTargetBtn = document.getElementById('removeTargetBtn');
const appSearch = document.getElementById('appSearch');

function bindDiscoverRowSelection() {
  document.querySelectorAll('#appsTable .app-row').forEach((row, idx) => {
    row.addEventListener('click', () => {
      selectedDiscoveredIndex = idx;
      document.querySelectorAll('#appsTable .app-row').forEach(r => {
        r.dataset.selected = 'false';
        r.className = 'app-row hover:bg-surface-container-high cursor-pointer';
        const iconBox = r.querySelector('.app-icon-box');
        if (iconBox) iconBox.className = 'app-icon-box w-8 h-8 shrink-0 rounded-sm bg-surface-container-high border border-outline-variant text-primary-tint grid place-items-center font-headline text-label-md';
        const pill = r.querySelector('.state-pill');
        if (pill) {
          pill.className = 'state-pill inline-flex items-center gap-1.5 px-2.5 py-1 rounded-sm bg-surface-container-high border border-outline-variant text-on-surface-variant font-label text-label-sm';
          pill.innerHTML = '<span data-design-text-token="label-sm">Available</span>';
        }
        const indicator = r.querySelector('.select-indicator');
        if (indicator) {
          indicator.className = 'select-indicator w-6 h-6 rounded-sm bg-surface-container border border-outline-variant grid place-items-center';
          indicator.innerHTML = '';
        }
      });
      row.dataset.selected = 'true';
      row.className = 'app-row bg-primary-deep/40 hover:bg-surface-container-high cursor-pointer';
      const iconBox = row.querySelector('.app-icon-box');
      if (iconBox) iconBox.className = 'app-icon-box w-8 h-8 shrink-0 rounded-sm bg-primary-deep border border-primary text-primary-tint grid place-items-center font-headline text-label-md';
      const pill = row.querySelector('.state-pill');
      if (pill) {
        pill.className = 'state-pill inline-flex items-center gap-1.5 px-2.5 py-1 rounded-sm bg-primary text-on-primary font-label text-label-sm';
        pill.innerHTML = '<span data-design-text-token="label-sm">Selected</span>';
      }
      const indicator = row.querySelector('.select-indicator');
      if (indicator) {
        indicator.className = 'select-indicator w-6 h-6 rounded-sm bg-primary border border-primary grid place-items-center';
        indicator.innerHTML = checkSvg;
      }
    });
  });
}

function applyAppSearchFilter() {
  const q = appSearch.value.trim().toLowerCase();
  document.querySelectorAll('#appsTable .app-row').forEach(row => {
    row.hidden = q !== '' && !row.innerText.toLowerCase().includes(q);
  });
}

function renderDiscoveredApps(items) {
  discoveredItems = Array.isArray(items) ? items : [];
  selectedDiscoveredIndex = discoveredItems.length > 0 ? 0 : -1;

  if (!appsTableBody) return;
  if (discoveredItems.length === 0) {
    appsTableBody.innerHTML = '<tr><td colspan="4" class="px-4 py-6 text-center font-body text-body-sm text-outline" data-design-text-token="body-sm">No matching applications found.</td></tr>';
    return;
  }

  appsTableBody.innerHTML = discoveredItems.map((item, idx) => {
    const selected = idx === 0;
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
      <tr class="app-row ${selected ? 'bg-primary-deep/40' : ''} hover:bg-surface-container-high cursor-pointer" data-selected="${selected ? 'true' : 'false'}">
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
        <td class="px-4 py-3 font-mono text-mono-sm text-on-surface-variant" data-design-text-token="mono-sm">${escapeHtml(item.executablePath || '')}</td>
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
}

function renderSavedTargets(items) {
  const list = Array.isArray(items) ? items : [];
  const badge = document.getElementById('targetsCountBadge');
  if (badge) badge.textContent = `${list.length} saved target${list.length === 1 ? '' : 's'}`;

  if (!savedTargetsTableBody) return;
  if (list.length === 0) {
    selectedSavedPolicyId = null;
    savedTargetsTableBody.innerHTML = '<tr><td colspan="6" class="px-4 py-6 text-center font-body text-body-sm text-outline" data-design-text-token="body-sm">No saved target policies yet.</td></tr>';
    return;
  }

  if (!selectedSavedPolicyId || !list.some(t => t.policyId === selectedSavedPolicyId)) {
    selectedSavedPolicyId = list[0].policyId;
  }

  savedTargetsTableBody.innerHTML = list.map(t => {
    const isSel = t.policyId === selectedSavedPolicyId;
    const signerText = t.signerSubjectContains ? t.signerSubjectContains : '(none)';
    const termText = t.allowSingleProcessTermination ? 'Opt-in Terminate' : 'Graceful Only';
    return `
      <tr class="saved-target-row cursor-pointer ${isSel ? 'bg-primary-deep/40' : 'hover:bg-surface-container-high'}" data-policy-id="${escapeHtml(t.policyId)}">
        <td class="px-4 py-3 font-mono text-mono-sm text-on-surface-variant" data-design-text-token="mono-sm">${escapeHtml(t.policyId)}</td>
        <td class="px-4 py-3 font-label text-label-md text-on-surface" data-design-text-token="label-md">${escapeHtml(t.displayName || t.policyId)}</td>
        <td class="px-4 py-3 font-mono text-mono-sm text-on-surface-variant" data-design-text-token="mono-sm">${escapeHtml(t.executablePath || '')}</td>
        <td class="px-4 py-3 font-body text-body-sm text-outline" data-design-text-token="body-sm">${escapeHtml(signerText)}</td>
        <td class="px-4 py-3 font-body text-body-sm text-on-surface-variant" data-design-text-token="body-sm">${escapeHtml(termText)}</td>
        <td class="px-4 py-3 text-right">
          <span class="inline-flex items-center px-2.5 py-1 rounded-sm bg-success-container border border-success-border text-on-success-container font-label text-label-sm" data-design-text-token="label-sm">Saved</span>
        </td>
      </tr>`;
  }).join('');

  savedTargetsTableBody.querySelectorAll('.saved-target-row').forEach(row => {
    row.addEventListener('click', () => {
      selectedSavedPolicyId = row.dataset.policyId;
      savedTargetsTableBody.querySelectorAll('.saved-target-row').forEach(r => {
        r.className = r.dataset.policyId === selectedSavedPolicyId
          ? 'saved-target-row cursor-pointer bg-primary-deep/40'
          : 'saved-target-row cursor-pointer hover:bg-surface-container-high';
      });
    });
  });
}

function requestDiscover() {
  if (!hasWebView) return;
  sendHost('targets.discover', {
    mode: discoverMode,
    onlyWithWindows: chkOnlyWithWindows ? chkOnlyWithWindows.checked : true
  });
}

document.querySelectorAll('.segment-btn').forEach(btn => {
  btn.addEventListener('click', () => {
    document.querySelectorAll('.segment-btn').forEach(b => {
      b.className = 'segment-btn px-3 py-1.5 rounded-sm text-outline hover:text-on-surface font-label text-label-sm';
    });
    btn.className = 'segment-btn is-popping px-3 py-1.5 rounded-sm bg-primary-deep text-on-primary-deep font-label text-label-sm';
    discoverMode = btn.dataset.mode === 'installed' ? 'installed' : 'running';
    if (hasWebView) {
      requestDiscover();
    } else {
      notify(discoverMode === 'running' ? 'Showing running applications' : 'Showing installed applications');
    }
  });
});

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
      notify('File picker would open in the Windows app');
    }
  });
}

if (addTargetBtn) {
  addTargetBtn.addEventListener('click', () => {
    if (!hasWebView) {
      notify('Selected application added to target policies');
      return;
    }
    const item = selectedDiscoveredIndex >= 0 ? discoveredItems[selectedDiscoveredIndex] : null;
    if (!item || !item.executablePath) {
      notify('Select an application first');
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
      notify('Selected target policy removed in this preview');
      return;
    }
    if (!selectedSavedPolicyId) {
      notify('Select a saved target policy to remove');
      return;
    }
    sendHost('targets.remove', { policyId: selectedSavedPolicyId });
  });
}

bindDiscoverRowSelection();
appSearch.addEventListener('input', applyAppSearchFilter);

// Schedule
const overnightToggleBtn = document.getElementById('overnightToggleBtn');
const overnightCollapse = document.getElementById('overnightCollapse');
const overnightChevron = document.getElementById('overnightChevron');
overnightToggleBtn.addEventListener('click', () => {
  const next = overnightCollapse.dataset.open === 'true' ? 'false' : 'true';
  overnightCollapse.dataset.open = next;
  overnightChevron.dataset.open = next;
  overnightToggleBtn.setAttribute('aria-expanded', next);
});

const dayOrder = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];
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
  document.querySelectorAll('.day-pill').forEach((pill, i) => {
    if (pill.dataset.on === 'true' && dayOrder[i]) {
      result.push(dayOrder[i]);
    }
  });
  return result;
}

const pickerState = {
  activeStep: 'start',
  mode: 'hour',
  start: { hour: 15, minute: 52, savedHour: 15, savedMinute: 52 },
  end:   { hour: 16, minute: 0,  savedHour: 16, savedMinute: 0 }
};
let currentArmDeg = 90;
let stepAdvanceTimer = null;

const stepStartBtn = document.getElementById('stepStartBtn');
const stepEndBtn = document.getElementById('stepEndBtn');
const summaryStart = document.getElementById('summaryStart');
const summaryEnd = document.getElementById('summaryEnd');
const pickerActiveLabel = document.getElementById('pickerActiveLabel');
const pickerHourBtn = document.getElementById('pickerHourBtn');
const pickerMinBtn = document.getElementById('pickerMinBtn');
const clockArm = document.getElementById('clockArm');
const clockLine = document.getElementById('clockLine');
const clockKnob = document.getElementById('clockKnob');
const clockNumbers = document.getElementById('clockNumbers');

function setArm(targetDeg, radius) {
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
  const step = pickerState.activeStep;
  const cur = pickerState[step];
  summaryStart.textContent = `${String(pickerState.start.hour).padStart(2, '0')}:${String(pickerState.start.minute).padStart(2, '0')}`;
  summaryEnd.textContent = `${String(pickerState.end.hour).padStart(2, '0')}:${String(pickerState.end.minute).padStart(2, '0')}`;
  stepStartBtn.setAttribute('aria-selected', step === 'start' ? 'true' : 'false');
  stepEndBtn.setAttribute('aria-selected', step === 'end' ? 'true' : 'false');
  const activeTabCls = 'flex items-center justify-between gap-2 px-3 py-2 rounded bg-primary-deep border border-primary text-on-primary-deep font-label text-label-sm transition-colors focus:outline-none focus-visible:ring-2 focus-visible:ring-primary-tint';
  const inactiveTabCls = 'flex items-center justify-between gap-2 px-3 py-2 rounded bg-surface-container border border-outline-variant text-outline hover:text-on-surface font-label text-label-sm transition-colors focus:outline-none focus-visible:ring-2 focus-visible:ring-primary-tint';
  stepStartBtn.className = step === 'start' ? activeTabCls : inactiveTabCls;
  stepEndBtn.className = step === 'end' ? activeTabCls : inactiveTabCls;
  pickerActiveLabel.textContent = step === 'start' ? 'Start time' : 'End time';
  document.getElementById('pickerNextOkBtn').textContent = step === 'start' ? 'NEXT: END TIME' : 'OK';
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
        stepAdvanceTimer = setTimeout(() => { pickerState.mode = 'minute'; renderUnifiedPicker(); }, 260);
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
        stepAdvanceTimer = setTimeout(() => { pickerState.mode = 'minute'; renderUnifiedPicker(); }, 260);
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
          stepAdvanceTimer = setTimeout(() => { pickerState.activeStep = 'end'; pickerState.mode = 'hour'; renderUnifiedPicker(); }, 300);
        }
      });
      clockNumbers.appendChild(btn);
    }
  }
}

stepStartBtn.addEventListener('click', () => { clearTimeout(stepAdvanceTimer); pickerState.activeStep = 'start'; pickerState.mode = 'hour'; renderUnifiedPicker(); });
stepEndBtn.addEventListener('click', () => { clearTimeout(stepAdvanceTimer); pickerState.activeStep = 'end'; pickerState.mode = 'hour'; renderUnifiedPicker(); });
pickerHourBtn.addEventListener('click', () => { clearTimeout(stepAdvanceTimer); pickerState.mode = 'hour'; renderUnifiedPicker(); });
pickerMinBtn.addEventListener('click', () => { clearTimeout(stepAdvanceTimer); pickerState.mode = 'minute'; renderUnifiedPicker(); });
document.getElementById('pickerCancelBtn').addEventListener('click', () => {
  clearTimeout(stepAdvanceTimer);
  pickerState.start.hour = pickerState.start.savedHour;
  pickerState.start.minute = pickerState.start.savedMinute;
  pickerState.end.hour = pickerState.end.savedHour;
  pickerState.end.minute = pickerState.end.savedMinute;
  pickerState.activeStep = 'start'; pickerState.mode = 'hour';
  renderUnifiedPicker();
  notify('Time range reset');
});
document.getElementById('pickerNextOkBtn').addEventListener('click', () => {
  clearTimeout(stepAdvanceTimer);
  if (pickerState.activeStep === 'start') {
    pickerState.activeStep = 'end'; pickerState.mode = 'hour'; renderUnifiedPicker();
  } else {
    pickerState.start.savedHour = pickerState.start.hour;
    pickerState.start.savedMinute = pickerState.start.minute;
    pickerState.end.savedHour = pickerState.end.hour;
    pickerState.end.savedMinute = pickerState.end.minute;
    notify(`Window time set: ${summaryStart.textContent} → ${summaryEnd.textContent}`);
  }
});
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
  document.getElementById('dateSummaryStart').textContent = formatShortDate(datePickerState.start);
  document.getElementById('dateSummaryEnd').textContent = formatShortDate(datePickerState.end);
  const sBtn = document.getElementById('dateStepStartBtn'), eBtn = document.getElementById('dateStepEndBtn');
  sBtn.setAttribute('aria-selected', step === 'start' ? 'true' : 'false');
  eBtn.setAttribute('aria-selected', step === 'end' ? 'true' : 'false');
  const activeTabCls = 'flex items-center justify-between gap-2 px-3 py-2 rounded bg-primary-deep border border-primary text-on-primary-deep font-label text-label-sm transition-colors focus:outline-none focus-visible:ring-2 focus-visible:ring-primary-tint';
  const inactiveTabCls = 'flex items-center justify-between gap-2 px-3 py-2 rounded bg-surface-container border border-outline-variant text-outline hover:text-on-surface font-label text-label-sm transition-colors focus:outline-none focus-visible:ring-2 focus-visible:ring-primary-tint';
  sBtn.className = step === 'start' ? activeTabCls : inactiveTabCls;
  eBtn.className = step === 'end' ? activeTabCls : inactiveTabCls;
  document.getElementById('datePickerActiveLabel').textContent = step === 'start' ? 'Start date (optional)' : 'End date (optional)';
  document.getElementById('datePickerBigDisplay').textContent = formatBigDate(curIso);
  document.getElementById('datePickerYearDisplay').textContent = curIso ? curIso.split('-')[0] : String(datePickerState.viewYear);
  document.getElementById('datePickerNextOkBtn').textContent = step === 'start' ? 'NEXT: END DATE' : 'OK';

  const calPrev = document.getElementById('calPrevMonth');
  const isAtMinMonth = datePickerState.viewYear === todayYear && datePickerState.viewMonth === todayMonth;
  calPrev.disabled = isAtMinMonth;
  calPrev.className = `w-7 h-7 rounded-full flex items-center justify-center transition-colors focus:outline-none focus-visible:ring-2 focus-visible:ring-primary-tint ${isAtMinMonth ? 'text-outline/40 cursor-not-allowed' : 'text-on-surface-variant hover:bg-surface-container-highest'}`;
  document.getElementById('calMonthLabel').textContent = `${monthNames[datePickerState.viewMonth]} ${datePickerState.viewYear}`;
  const grid = document.getElementById('calDaysGrid');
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
document.getElementById('dateStepStartBtn').addEventListener('click', () => { datePickerState.activeStep = 'start'; renderDatePicker(); });
document.getElementById('dateStepEndBtn').addEventListener('click', () => { datePickerState.activeStep = 'end'; renderDatePicker(); });
document.getElementById('calPrevMonth').addEventListener('click', () => {
  if (datePickerState.viewYear === todayYear && datePickerState.viewMonth === todayMonth) return;
  datePickerState.viewMonth--;
  if (datePickerState.viewMonth < 0) { datePickerState.viewMonth = 11; datePickerState.viewYear--; }
  renderDatePicker();
});
document.getElementById('calNextMonth').addEventListener('click', () => {
  datePickerState.viewMonth++;
  if (datePickerState.viewMonth > 11) { datePickerState.viewMonth = 0; datePickerState.viewYear++; }
  renderDatePicker();
});
document.getElementById('datePickerClearBtn').addEventListener('click', () => { datePickerState.start = null; datePickerState.end = null; datePickerState.activeStep = 'start'; renderDatePicker(); notify('Optional dates cleared (Always active)'); });
document.getElementById('datePickerCancelBtn').addEventListener('click', () => { datePickerState.start = datePickerState.savedStart; datePickerState.end = datePickerState.savedEnd; datePickerState.activeStep = 'start'; renderDatePicker(); notify('Date range reset'); });
document.getElementById('datePickerNextOkBtn').addEventListener('click', () => {
  if (datePickerState.activeStep === 'start') { datePickerState.activeStep = 'end'; renderDatePicker(); }
  else {
    datePickerState.savedStart = datePickerState.start; datePickerState.savedEnd = datePickerState.end;
    const label = (datePickerState.start || datePickerState.end) ? `${formatShortDate(datePickerState.start)} → ${formatShortDate(datePickerState.end)}` : 'Always active';
    notify(`Date range set: ${label}`);
  }
});
renderDatePicker();

let scheduleWindows = [];
let selectedScheduleId = null;
const scheduleTableBody = document.getElementById('scheduleTableBody');
const windowIdInput = document.getElementById('windowId');
const selectedWindowLabel = document.getElementById('selectedWindowLabel');
const chkWindowEnabled = document.getElementById('chkWindowEnabled');
const saveWindowBtn = document.getElementById('saveWindowBtn');
const removeWindowBtn = document.getElementById('removeWindowBtn');

function parseTimeHm(hm) {
  const parts = String(hm || '00:00').split(':');
  const h = Math.max(0, Math.min(23, parseInt(parts[0], 10) || 0));
  const m = Math.max(0, Math.min(59, parseInt(parts[1], 10) || 0));
  return { hour: h, minute: m };
}

function loadWindowIntoEditor(w) {
  if (!w) return;
  selectedScheduleId = w.windowId;
  if (windowIdInput) windowIdInput.value = w.windowId || '';
  if (selectedWindowLabel) selectedWindowLabel.textContent = `Selected window: ${w.windowId || 'new'}`;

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
  document.querySelectorAll('.day-pill').forEach((pill, i) => {
    setDayPillState(pill, activeSet.has(dayOrder[i]));
  });

  if (chkWindowEnabled) chkWindowEnabled.checked = w.enabled !== false;
}

function renderScheduleList(data) {
  scheduleWindows = Array.isArray(data?.items) ? data.items : [];
  const tzDisplay = data?.timeZoneDisplayName || data?.timeZoneId || '';
  const tzText = document.getElementById('timeZoneText');
  if (tzText && tzDisplay) tzText.textContent = tzDisplay;

  const enabledCount = scheduleWindows.filter(w => w.enabled !== false).length;
  const badge = document.getElementById('scheduleCountBadge');
  if (badge) badge.textContent = `${enabledCount} enabled window${enabledCount === 1 ? '' : 's'}`;

  if (!scheduleTableBody) return;
  if (scheduleWindows.length === 0) {
    selectedScheduleId = null;
    scheduleTableBody.innerHTML = '<tr><td colspan="7" class="px-4 py-6 text-center font-body text-body-sm text-outline" data-design-text-token="body-sm">No schedule windows configured.</td></tr>';
    return;
  }

  if (!selectedScheduleId || !scheduleWindows.some(w => w.windowId === selectedScheduleId)) {
    selectedScheduleId = scheduleWindows[0].windowId;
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
        <td class="px-4 py-3 font-body text-body-sm text-on-surface-variant" data-design-text-token="body-sm">${escapeHtml(tzDisplay || w.timeZoneId || 'Local')}</td>
        <td class="px-4 py-3 text-right">
          <span class="inline-flex items-center px-2.5 py-1 rounded-sm ${enabled ? 'bg-success-container border border-success-border text-on-success-container' : 'bg-surface-container-high border border-outline-variant text-outline'} font-label text-label-sm" data-design-text-token="label-sm">${enabled ? 'Yes' : 'No'}</span>
        </td>
      </tr>`;
  }).join('');

  scheduleTableBody.querySelectorAll('.schedule-row').forEach(row => {
    row.addEventListener('click', () => {
      const target = scheduleWindows.find(w => w.windowId === row.dataset.windowId);
      if (target) {
        loadWindowIntoEditor(target);
        scheduleTableBody.querySelectorAll('.schedule-row').forEach(r => {
          r.className = r.dataset.windowId === selectedScheduleId
            ? 'schedule-row cursor-pointer bg-primary-deep/40'
            : 'schedule-row cursor-pointer hover:bg-surface-container-high';
        });
      }
    });
  });

  const active = scheduleWindows.find(w => w.windowId === selectedScheduleId);
  if (active) loadWindowIntoEditor(active);
}

if (saveWindowBtn) {
  saveWindowBtn.addEventListener('click', () => {
    const id = windowIdInput ? windowIdInput.value.trim() : '';
    if (!id) {
      notify('Enter a Window ID before saving');
      return;
    }
    const startLocal = `${String(pickerState.start.hour).padStart(2, '0')}:${String(pickerState.start.minute).padStart(2, '0')}`;
    const endLocal = `${String(pickerState.end.hour).padStart(2, '0')}:${String(pickerState.end.minute).padStart(2, '0')}`;
    const daysOfWeek = getSelectedDays();
    if (daysOfWeek.length === 0) {
      notify('Select at least one day of the week');
      return;
    }
    if (!hasWebView) {
      notify('Schedule window saved in this preview');
      return;
    }
    sendHost('schedule.save', {
      windowId: id,
      startLocal,
      endLocal,
      startDate: datePickerState.start || null,
      endDate: datePickerState.end || null,
      daysOfWeek,
      enabled: chkWindowEnabled ? chkWindowEnabled.checked : true
    });
  });
}

if (removeWindowBtn) {
  removeWindowBtn.addEventListener('click', () => {
    const id = (windowIdInput && windowIdInput.value.trim()) || selectedScheduleId;
    if (!id) {
      notify('Select a schedule window to remove');
      return;
    }
    if (!hasWebView) {
      notify('Selected schedule window would be removed');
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

function setStartupToggleVisual(enabled) {
  chkStartup.checked = !!enabled;
  startupSwitch.setAttribute('aria-checked', String(!!enabled));
  startupTrack.className = enabled
    ? 'toggle-track relative inline-flex items-center w-11 h-6 rounded-full bg-primary border border-primary-bright p-0.5'
    : 'toggle-track relative inline-flex items-center w-11 h-6 rounded-full bg-surface-container-highest border border-outline-variant p-0.5';
}

function updateDetectionLockUi(locked) {
  const lockBadgeText = document.getElementById('lockBadgeText');
  if (lockBadgeText && hasWebView) {
    lockBadgeText.textContent = locked ? 'Locked · Active window/monitoring' : 'Unlocked · Local configuration';
  }
  const controls = [inputThreshold, inputConfirmCount, inputGraceMs, inputFrameAge, inputQueueCap, inputCpuThreads, inputManifest, document.getElementById('resetDefaultsBtn')];
  controls.forEach(el => {
    if (!el) return;
    el.disabled = !!locked;
    el.classList.toggle('opacity-60', !!locked);
    el.classList.toggle('cursor-not-allowed', !!locked);
  });
}

function renderSettingsData(data) {
  if (!data) return;
  if (typeof data.positiveThreshold === 'number') inputThreshold.value = data.positiveThreshold.toFixed(2);
  if (typeof data.confirmationCount === 'number') inputConfirmCount.value = String(data.confirmationCount);
  if (typeof data.gracePeriodMs === 'number') inputGraceMs.value = String(data.gracePeriodMs);
  if (typeof data.maxFrameAgeMs === 'number') inputFrameAge.value = String(data.maxFrameAgeMs);
  if (typeof data.queueCapacity === 'number') inputQueueCap.value = String(data.queueCapacity);
  if (typeof data.cpuThreadLimit === 'number') inputCpuThreads.value = String(data.cpuThreadLimit);
  if (typeof data.auditRetentionDays === 'number') inputAuditDays.value = String(data.auditRetentionDays);
  if (typeof data.auditMaxEntries === 'number') inputAuditMax.value = String(data.auditMaxEntries);
  if (typeof data.modelManifestPath === 'string') inputManifest.value = data.modelManifestPath;
  setStartupToggleVisual(!!data.startWithWindows);

  const modelStatusTitle = document.getElementById('modelStatusTitle');
  const modelStatusDesc = document.getElementById('modelStatusDesc');
  const modelStatusBanner = document.getElementById('modelStatusBanner');
  if (modelStatusTitle && modelStatusDesc && modelStatusBanner) {
    const ready = !!data.modelReady;
    modelStatusTitle.textContent = ready ? 'Verified · Ready' : 'Not Ready · Fail-Closed';
    modelStatusDesc.textContent = `${data.modelSource === 'configured' ? 'Custom manifest' : 'Bundled model'} · ${data.modelStatusReason || 'unknown'}`;
    modelStatusBanner.className = ready
      ? 'flex flex-wrap items-center justify-between gap-3 rounded-md bg-success-container border border-success-border px-4 py-3 text-on-success-container'
      : 'flex flex-wrap items-center justify-between gap-3 rounded-md bg-warning-container border border-warning-border px-4 py-3 text-on-warning-container';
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
    adbBridgeStatus.textContent = data.localOnly ? '127.0.0.1 · Local only (no ADB)' : 'Unavailable';
    adbBridgeStatus.className = 'font-mono text-mono-sm text-on-surface';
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

startupSwitch.addEventListener('click', () => {
  const next = !chkStartup.checked;
  setStartupToggleVisual(next);
  notify(`Start with Windows ${next ? 'enabled' : 'disabled'} (save to apply)`);
});

const adbToggleBtn = document.getElementById('adbToggleBtn');
const adbCollapse = document.getElementById('adbCollapse');
const adbChevron = document.getElementById('adbChevron');
adbToggleBtn.addEventListener('click', () => {
  const next = adbCollapse.dataset.open === 'true' ? 'false' : 'true';
  adbCollapse.dataset.open = next;
  adbChevron.dataset.open = next;
  adbToggleBtn.setAttribute('aria-expanded', next);
  if (next === 'true' && hasWebView) {
    sendHost('diagnostics.check');
  }
});
document.getElementById('runAdbCheckBtn').addEventListener('click', () => {
  if (hasWebView) {
    sendHost('diagnostics.check');
  } else {
    document.getElementById('adbHeartbeatText').textContent = 'Preview mode · 127.0.0.1 local only';
    notify('Local diagnostics checked in preview');
  }
});

const unlockModal = document.getElementById('unlockModal');
let modalCloseTimer = null;
function openModal() { clearTimeout(modalCloseTimer); unlockModal.hidden = false; unlockModal.dataset.state = 'open'; }
function closeModal() {
  if (unlockModal.hidden || unlockModal.dataset.state === 'closing') return;
  unlockModal.dataset.state = 'closing';
  modalCloseTimer = setTimeout(() => { unlockModal.hidden = true; unlockModal.dataset.state = 'closed'; }, 160);
}
document.getElementById('openUnlockModalBtn').addEventListener('click', openModal);
document.getElementById('closeUnlockModalX').addEventListener('click', closeModal);
document.getElementById('cancelUnlockBtn').addEventListener('click', closeModal);
unlockModal.addEventListener('click', (e) => { if (e.target === unlockModal) closeModal(); });
document.addEventListener('keydown', (e) => { if (e.key === 'Escape' && !unlockModal.hidden) closeModal(); });
document.getElementById('confirmUnlockBtn').addEventListener('click', () => {
  document.getElementById('lockBadgeText').textContent = 'Unlocked · 04:59';
  closeModal();
  notify('Temporary unlock requested (tamper guard remains enforced during active windows)');
});

document.getElementById('saveSettingsBtn').addEventListener('click', () => {
  const payload = {
    positiveThreshold: parseFloat(inputThreshold.value),
    confirmationCount: parseInt(inputConfirmCount.value, 10),
    gracePeriodMs: parseInt(inputGraceMs.value, 10),
    maxFrameAgeMs: parseInt(inputFrameAge.value, 10),
    queueCapacity: parseInt(inputQueueCap.value, 10),
    cpuThreadLimit: parseInt(inputCpuThreads.value, 10),
    auditRetentionDays: parseInt(inputAuditDays.value, 10),
    auditMaxEntries: parseInt(inputAuditMax.value, 10),
    modelManifestPath: inputManifest.value.trim(),
    startWithWindows: chkStartup.checked
  };
  if (hasWebView) {
    sendHost('settings.save', payload);
  } else {
    notify(`Settings saved locally (threshold ${inputThreshold.value}, startup ${chkStartup.checked ? 'enabled' : 'disabled'})`);
  }
});

document.getElementById('reverifyBtn').addEventListener('click', () => {
  const customPath = inputManifest.value.trim();
  if (hasWebView) {
    sendHost('settings.reverifyModel', { modelManifestPath: customPath });
  } else {
    document.getElementById('modelStatusTitle').textContent = 'Verified · Ready';
    document.getElementById('modelStatusDesc').textContent = customPath ? `Custom manifest · ${customPath}` : 'Bundled model · model_verified';
    notify('Model manifest verified successfully');
  }
});

document.getElementById('resetDefaultsBtn').addEventListener('click', () => {
  inputThreshold.value = '0.50';
  inputConfirmCount.value = '3';
  inputGraceMs.value = '3000';
  inputFrameAge.value = '5000';
  inputQueueCap.value = '4';
  inputCpuThreads.value = '2';
  notify('Detection & processing values reset to defaults (0.50 threshold)');
});

document.getElementById('refreshPendingBtn').addEventListener('click', () => {
  if (hasWebView) sendHost('pending.list');
  else notify('Pending cooldown queue refreshed (0 requests)');
});
document.getElementById('cancelSelectedBtn').addEventListener('click', () => {
  if (!hasWebView) { notify('No pending cooldown request selected'); return; }
  if (!selectedPendingId) { notify('Select a pending cooldown request first'); return; }
  sendHost('pending.cancel', { requestId: selectedPendingId });
});
document.getElementById('applyReadyBtn').addEventListener('click', () => {
  if (!hasWebView) { notify('No cooldown request is ready to apply'); return; }
  if (!selectedPendingId) { notify('Select a ready cooldown request first'); return; }
  sendHost('pending.apply', { requestId: selectedPendingId });
});

let toastTimer;
function notify(msg) {
  const toast = document.getElementById('toast');
  toast.textContent = msg;
  toast.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { toast.hidden = true; }, 2600);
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
        if (msg.payload?.action) {
          notify(`Single check: ${msg.payload.action} (${msg.payload.reason || 'ok'})`);
        }
        break;
      case 'targets.list':
        renderSavedTargets(msg.payload?.items);
        break;
      case 'targets.discovered':
        renderDiscoveredApps(msg.payload?.items);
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
          renderDiscoveredApps(discoveredItems);
          notify(`Selected executable: ${msg.payload.displayName || msg.payload.executablePath}`);
        }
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
        if (msg.payload?.message) notify(msg.payload.message);
        break;
    }
  });

  sendHost('ready');
}
