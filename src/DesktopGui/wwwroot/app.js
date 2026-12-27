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
    }

    // Dashboard
    const heroCard = document.getElementById('heroCard');
    const pauseBtn = document.getElementById('pauseBtn');
    const pauseBtnText = document.getElementById('pauseBtnText');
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
    const footerDot = document.getElementById('footerDot');
    const footerStatus = document.getElementById('footerStatus');
    const timedLockCard = document.getElementById('timedLockCard');
    const lockProgressFill = document.getElementById('lockProgressFill');
    const lockProgressText = document.getElementById('lockProgressText');

    let progressVal = 68;
    function refreshWithProgress() {
      progressVal = progressVal >= 96 ? 42 : progressVal + 12;
      lockProgressFill.style.width = progressVal + '%';
      lockProgressText.textContent = progressVal + '%';
      notify('Status refreshed in this preview');
    }

    let isPaused = false;
    pauseBtn.addEventListener('click', () => {
      isPaused = !isPaused;
      shieldActive.hidden = isPaused;
      shieldStopped.hidden = !isPaused;

      heroCard.classList.remove('hero-card-pop');
      void heroCard.offsetWidth;
      heroCard.classList.add('hero-card-pop');

      heroDesc.classList.remove('hero-desc-swap');
      void heroDesc.offsetWidth;
      heroDesc.classList.add('hero-desc-swap');

      if (isPaused) {
        pauseBtnText.textContent = 'Resume Monitoring';
        heroTitle.textContent = 'Protection is paused';
        heroDesc.textContent = 'Monitoring loop is paused. Selected applications are not being checked until you resume.';
        heroStatusText.textContent = 'Monitoring loop · Paused';
        headerStatusText.textContent = 'Monitoring Paused';
        statLoopValue.textContent = 'Paused';
        statLoopNote.textContent = 'Standby · manual pause';
        footerStatus.textContent = 'Monitoring loop: Paused';

        heroCard.className = 'hero-card-transition hero-card-pop h-full lg:col-span-7 bg-gradient-to-br from-surface-container-highest to-surface-container border border-warning-border rounded-xl p-5 flex flex-col justify-between gap-5';
        heroStatusPill.className = 'hero-card-transition inline-flex items-center self-start gap-2 bg-warning-container border border-warning-border text-on-warning-container rounded-full px-3 py-1';
        heroStatusDot.className = 'hero-card-transition w-2 h-2 rounded-full bg-warning';
        headerStatusPill.className = 'inline-flex items-center gap-2 px-3 py-1.5 rounded-full bg-warning-container border border-warning-border text-on-warning-container';
        headerStatusDot.className = 'w-2 h-2 rounded-full bg-warning';
        statLoopNote.className = 'font-body text-body-sm text-warning tabular-nums';
        footerDot.className = 'w-2 h-2 rounded-full bg-warning';
        timedLockCard.hidden = true;
        notify('Monitoring paused in this preview');
      } else {
        pauseBtnText.textContent = 'Pause Monitoring';
        heroTitle.textContent = 'Protection is running';
        heroDesc.textContent = 'The monitoring loop is healthy. Only selected applications are checked while they are actively in use.';
        heroStatusText.textContent = 'Monitoring loop · Active-Healthy';
        headerStatusText.textContent = 'Monitoring Active';
        statLoopValue.textContent = 'Active';
        statLoopNote.textContent = 'Healthy · 5 ticks';
        footerStatus.textContent = 'Monitoring loop: Active-Healthy';

        heroCard.className = 'hero-card-transition hero-card-pop h-full lg:col-span-7 bg-gradient-to-br from-surface-container-highest to-surface-container border border-outline-variant rounded-xl p-5 flex flex-col justify-between gap-5';
        heroStatusPill.className = 'hero-card-transition inline-flex items-center self-start gap-2 bg-success-container border border-success-border text-on-success-container rounded-full px-3 py-1';
        heroStatusDot.className = 'hero-card-transition w-2 h-2 rounded-full bg-success';
        headerStatusPill.className = 'inline-flex items-center gap-2 px-3 py-1.5 rounded-full bg-success-container border border-success-border text-on-success-container';
        headerStatusDot.className = 'w-2 h-2 rounded-full bg-success';
        statLoopNote.className = 'font-body text-body-sm text-success tabular-nums';
        footerDot.className = 'w-2 h-2 rounded-full bg-success';
        timedLockCard.hidden = false;
        timedLockCard.classList.remove('timed-lock-enter');
        void timedLockCard.offsetWidth;
        timedLockCard.classList.add('timed-lock-enter');
        notify('Monitoring resumed in this preview');
      }
    });

    // Targets
    const checkSvg = '<svg width="14" height="14" viewBox="0 0 16 16" aria-hidden="true"><path class="check-path" d="M3.2 8.4l3.1 3.2 6.5-7" fill="none" stroke="#ffffff" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"></path></svg>';

    document.querySelectorAll('.segment-btn').forEach(btn => {
      btn.addEventListener('click', () => {
        document.querySelectorAll('.segment-btn').forEach(b => {
          b.className = 'segment-btn px-3 py-1.5 rounded-sm text-outline hover:text-on-surface font-label text-label-sm';
        });
        btn.className = 'segment-btn is-popping px-3 py-1.5 rounded-sm bg-primary-deep text-on-primary-deep font-label text-label-sm';
        notify(btn.dataset.mode === 'running' ? 'Showing running applications' : 'Showing installed applications');
      });
    });

    document.querySelectorAll('#appsTable .app-row').forEach(row => {
      row.addEventListener('click', () => {
        document.querySelectorAll('#appsTable .app-row').forEach(r => {
          r.dataset.selected = 'false';
          r.className = 'app-row hover:bg-surface-container-high cursor-pointer';
          const iconBox = r.querySelector('.app-icon-box');
          if (iconBox) iconBox.className = 'app-icon-box w-8 h-8 shrink-0 rounded-sm bg-surface-container-high border border-outline-variant text-primary-tint grid place-items-center font-headline text-label-md';
          const pill = r.querySelector('.state-pill');
          pill.className = 'state-pill inline-flex items-center gap-1.5 px-2.5 py-1 rounded-sm bg-surface-container-high border border-outline-variant text-on-surface-variant font-label text-label-sm';
          pill.innerHTML = '<span data-design-text-token="label-sm">Available</span>';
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
        pill.className = 'state-pill inline-flex items-center gap-1.5 px-2.5 py-1 rounded-sm bg-primary text-on-primary font-label text-label-sm';
        pill.innerHTML = '<span data-design-text-token="label-sm">Selected</span>';
        const indicator = row.querySelector('.select-indicator');
        if (indicator) {
          indicator.className = 'select-indicator w-6 h-6 rounded-sm bg-primary border border-primary grid place-items-center';
          indicator.innerHTML = checkSvg;
        }
      });
    });

    const appSearch = document.getElementById('appSearch');
    appSearch.addEventListener('input', () => {
      const q = appSearch.value.trim().toLowerCase();
      document.querySelectorAll('#appsTable .app-row').forEach(row => {
        row.hidden = q !== '' && !row.innerText.toLowerCase().includes(q);
      });
    });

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

    document.querySelectorAll('.day-pill').forEach(pill => {
      pill.addEventListener('click', () => {
        const isOn = pill.dataset.on === 'true';
        pill.dataset.on = isOn ? 'false' : 'true';
        pill.className = isOn
          ? 'day-pill px-3 py-1.5 rounded-sm bg-surface-container-lowest border border-outline-variant text-outline font-label text-label-sm'
          : 'day-pill px-3 py-1.5 rounded-sm bg-primary-deep border border-primary text-on-primary-deep font-label text-label-sm';
        pill.classList.remove('is-popping');
        void pill.offsetWidth;
        pill.classList.add('is-popping');
      });
    });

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

    // Settings
    const chkStartup = document.getElementById('chk-startup');
    const startupSwitch = document.getElementById('startupSwitch');
    const startupTrack = document.getElementById('startupTrack');
    startupSwitch.addEventListener('click', () => {
      const next = !chkStartup.checked;
      chkStartup.checked = next;
      startupSwitch.setAttribute('aria-checked', String(next));
      startupTrack.className = next
        ? 'toggle-track relative inline-flex items-center w-11 h-6 rounded-full bg-primary border border-primary-bright p-0.5'
        : 'toggle-track relative inline-flex items-center w-11 h-6 rounded-full bg-surface-container-highest border border-outline-variant p-0.5';
      notify(`Start with Windows ${next ? 'enabled' : 'disabled'}`);
    });

    const adbToggleBtn = document.getElementById('adbToggleBtn');
    const adbCollapse = document.getElementById('adbCollapse');
    const adbChevron = document.getElementById('adbChevron');
    adbToggleBtn.addEventListener('click', () => {
      const next = adbCollapse.dataset.open === 'true' ? 'false' : 'true';
      adbCollapse.dataset.open = next;
      adbChevron.dataset.open = next;
      adbToggleBtn.setAttribute('aria-expanded', next);
    });
    document.getElementById('runAdbCheckBtn').addEventListener('click', () => {
      document.getElementById('adbHeartbeatText').textContent = 'Verified just now · 1ms';
      notify('ADB bridge & device lock check passed');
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
      notify('Settings unlocked for 5 minutes');
    });

    document.getElementById('saveSettingsBtn').addEventListener('click', () => {
      notify(`Settings saved locally (threshold ${document.getElementById('input-threshold').value}, startup ${chkStartup.checked ? 'enabled' : 'disabled'})`);
    });
    document.getElementById('reverifyBtn').addEventListener('click', () => {
      const customPath = document.getElementById('input-manifest').value.trim();
      document.getElementById('modelStatusTitle').textContent = 'Verified · Ready';
      document.getElementById('modelStatusDesc').textContent = customPath ? `Custom manifest · ${customPath}` : 'Bundled model · model_verified';
      notify('Model manifest verified successfully');
    });
    document.getElementById('resetDefaultsBtn').addEventListener('click', () => {
      document.getElementById('input-threshold').value = '0.70';
      document.getElementById('input-confirm-count').value = '3';
      document.getElementById('input-grace-ms').value = '3000';
      document.getElementById('input-frame-age').value = '5000';
      document.getElementById('input-queue-cap').value = '4';
      document.getElementById('input-cpu-threads').value = '2';
      notify('Detection & processing values reset to defaults');
    });
    document.getElementById('refreshPendingBtn').addEventListener('click', () => notify('Pending cooldown queue refreshed (0 requests)'));
    document.getElementById('cancelSelectedBtn').addEventListener('click', () => notify('No pending cooldown request selected'));
    document.getElementById('applyReadyBtn').addEventListener('click', () => notify('No cooldown request is ready to apply'));

    let toastTimer;
    function notify(msg) {
      const toast = document.getElementById('toast');
      toast.textContent = msg;
      toast.hidden = false;
      clearTimeout(toastTimer);
      toastTimer = setTimeout(() => { toast.hidden = true; }, 2200);
    }
