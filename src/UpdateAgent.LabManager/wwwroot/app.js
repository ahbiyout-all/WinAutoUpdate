let staleThresholdSeconds = 90;
const ABSENT = '없음';
const UNKNOWN = '확인 불가';

let agents = [];
let jobs = [];
let audit = [];
let overview = {};
let lastRefreshAt = null;
let selected = new Set();
let openJobId = null;
let detailJob = null;
let lastError = '';
let pendingJobId = null;
let osFilter = 'all';
let osFilterUnknown = false;
let bulkTargetScope = 'selected';
let startTargetIds = [];
let agentPolicies = {};
let startCapability = null;
let agentPolicyCapability = null;
let agentPolicyTargetId = null;
let autoLogonTargetId = null;
let autoLogonStatus = null;
let autoLogonMachineName = '';
let savedPolicySelection = { withOverride: 0, total: 0 };
let installedAgent = null;
let installedSnapshot = null;
let installedSelected = new Set();
let installedPollToken = 0;
let agentRegisterRecords = [];
let agentRegisterBusyId = null;

const BULK_SCOPE_LABELS = {
  selected: '선택한 PC',
  filtered: '현재 필터 PC',
  all: '전체 PC',
};

const OS_GROUPS = [
  { id: 'windows-11', label: 'Windows 11', tone: 'blue' },
  { id: 'windows-10', label: 'Windows 10 ESU', tone: 'amber' },
  { id: 'ltsc', label: 'LTSC / IoT LTSC', tone: 'purple' },
  { id: 'server', label: 'Windows Server', tone: 'green' },
  { id: 'server-core', label: 'Server Core', tone: 'gray' },
  { id: 'unknown', label: '미확인 OS', tone: 'gray' },
];

// 필터 URL에는 허용 목록의 식별자만 실을 수 있다. 비밀 키와 값은 어떤 경로로도 포함하지 않는다.
const FILTER_VALUE_MAX = 64;
const SENSITIVE_KEY_PATTERN = /(?:token|secret|password|passwd|pwd|api[-_]?key|auth|credential|session)/i;
const AUTO_LOGON_SKIP_KEY = 'updateagent.autologon.skip-if-configured';
const DASHBOARD_OS_IDS = new Set(['all', ...OS_GROUPS.map((group) => group.id)]);
const UNKNOWN_FILTER_NOTICE = '필터 값 확인 불가: 알 수 없는 값은 무시하고 전체로 표시합니다.';

const POLICY_PRESETS = {
  custom: {
    label: '사용자 설정',
    hint: '체크박스를 직접 지정했습니다.',
    values: null,
  },
  standard: {
    label: '표준',
    hint: '보안 · 중요 · 권장 업데이트를 설치합니다. 드라이버는 제외되고 로그온으로 일시중지하지 않습니다.',
    values: {
      security: true, critical: true, important: true, optional: false,
      drivers: false, definitions: false, feature: false, overlay: true,
      pauseUser: false, rebootNever: false, maxReboots: 5,
    },
  },
  'security-only': {
    label: '보안 중심',
    hint: '보안 · 중요 업데이트만 설치하고 재부팅 횟수를 줄입니다. 로그온으로 일시중지하지 않습니다.',
    values: {
      security: true, critical: true, important: false, optional: false,
      drivers: false, definitions: false, feature: false, overlay: true,
      pauseUser: false, rebootNever: false, maxReboots: 3,
    },
  },
  'server-safe': {
    label: '서버 안전',
    hint: '정의 업데이트를 포함하고 자동 재부팅과 오버레이를 끕니다. 로그온으로 일시중지하지 않습니다.',
    values: {
      security: true, critical: true, important: true, optional: false,
      drivers: false, definitions: true, feature: false, overlay: false,
      pauseUser: false, rebootNever: true, maxReboots: 5,
    },
  },
  full: {
    label: '전체',
    hint: '선택 · 드라이버 · 정의 업데이트까지 모두 포함합니다. 로그온으로 일시중지하지 않습니다.',
    values: {
      security: true, critical: true, important: true, optional: true,
      drivers: true, definitions: true, feature: false, overlay: true,
      pauseUser: false, rebootNever: false, maxReboots: 5,
    },
  },
};

const POLICY_IDS = {
  security: 'security',
  critical: 'critical',
  important: 'important',
  optional: 'optional',
  drivers: 'drivers',
  definitions: 'definitions',
  feature: 'feature',
  latestUpdates: 'latest-updates',
  microsoftProducts: 'microsoft-products',
  overlay: 'overlay',
  pauseUser: 'pause-user',
  rebootNever: 'reboot-never',
  maxReboots: 'max-reboots',
  preStartRebootNotice: 'pre-start-reboot-notice',
};

const $ = (sel) => document.querySelector(sel);
const el = (tag, cls, text) => {
  const node = document.createElement(tag);
  if (cls) node.className = cls;
  if (text !== undefined && text !== null) node.textContent = text;
  return node;
};

function escapeHtml(text) {
  return String(text ?? '')
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;');
}

async function api(path, options = {}) {
  const headers = Object.assign(
    options.body ? { 'Content-Type': 'application/json' } : {},
    options.headers || {}
  );
  const response = await UaAdminAuth.adminFetch(path, Object.assign({}, options, { headers }));
  if (!response.ok) {
    let message = `요청 실패 (${response.status})`;
    try {
      const body = await response.json();
      const messages = [...new Set([body.error, ...(body.errors || [])].filter(Boolean))];
      message = messages.length > 0 ? messages.join(' / ') : message;
    } catch {}
    const error = new Error(message);
    error.unauthorized = response.status === 401;
    throw error;
  }
  if (response.status === 204) return null;
  return await response.json();
}

function setError(message) {
  lastError = message || '';
  const box = $('#error-box');
  if (!box) return;
  if (!message) {
    box.classList.add('hidden');
    box.textContent = '';
  } else {
    box.classList.remove('hidden');
    box.textContent = message;
  }
}

function toast(message, kind = 'info') {
  const host = $('#toast-host');
  const item = el('div', `toast toast-${kind}`, message);
  host.appendChild(item);
  setTimeout(() => item.classList.add('show'), 10);
  setTimeout(() => {
    item.classList.remove('show');
    setTimeout(() => item.remove(), 250);
  }, 3800);
}

function stateInfo(state) {
  const map = {
    offline: ['오프라인', 'gray'],
    online: ['온라인', 'green'],
    idle: ['대기', 'green'],
    busy: ['작업 중', 'blue'],
    paused: ['일시중지', 'amber'],
    rebooting: ['재부팅', 'purple'],
    needsattention: ['확인 필요', 'red'],
    error: ['오류', 'red'],
  };
  return map[String(state).toLowerCase()] || [state, 'gray'];
}

function jobStateInfo(job) {
  // 문자열 상태와 작업 요약 객체를 모두 받는다. 요약이면 부분 실패(완료+실패 항목)를
  // 초록 "완료"로만 보여 주지 않고 확인이 필요한 상태로 표시한다.
  const state = job && typeof job === 'object' ? job.state : job;
  const map = {
    pending: ['대기', 'gray'],
    preflight: ['사전 점검', 'blue'],
    scanning: ['검색 중', 'blue'],
    downloading: ['다운로드', 'blue'],
    installing: ['설치 중', 'blue'],
    pendingreboot: ['재부팅 대기', 'amber'],
    rebooting: ['재부팅 중', 'purple'],
    paused: ['일시중지', 'amber'],
    completed: ['완료', 'green'],
    failed: ['실패', 'red'],
    cancelled: ['취소됨', 'gray'],
  };
  const key = String(state || '').toLowerCase();
  const [label, tone] = map[key] || [state, 'gray'];
  const failed = job && typeof job === 'object'
    ? (Number(job.failedItems) || 0)
    : 0;
  if (key === 'completed' && (job?.hasWarnings === true || failed > 0)) {
    return [failed > 0 ? `완료(실패 ${failed})` : '완료(확인 필요)', 'amber'];
  }
  return [label, tone];
}

function chip(label, tone) {
  return `<span class="chip chip-${tone}">${escapeHtml(label)}</span>`;
}

// 서버가 판정을 보내지 않은 필드는 true/false로 추측하지 않고 확인 불가로 표시한다.
function integrityChips(record) {
  const state = record?.integrity || {};
  const chips = [];
  if (state.integrityUnavailable !== false) chips.push(chip('무결성 확인 불가', 'gray'));
  if (state.configChanged === true) chips.push(chip('설정 변경', 'red'));
  if (state.versionMismatch === true) chips.push(chip('버전 불일치', 'red'));
  else if (state.versionUnknown !== false && state.versionExpected !== false) chips.push(chip('버전 확인 불가', 'gray'));
  if (state.departed === true) chips.push(chip('이탈', 'red'));
  return chips.join(' ');
}

function isActiveJobState(state) {
  return !['completed', 'failed', 'cancelled'].includes(String(state || '').toLowerCase());
}

// ---------------- OS 구분 / 업데이트 옵션 ----------------

function osGroup(os) {
  const productName = String(os?.productName || '');
  const id = os?.groupId || (
    os?.isServerCore ? 'server-core'
      : os?.isServer ? 'server'
        : os?.isLtsc ? 'ltsc'
          : os?.isWindows10 ? 'windows-10'
            : (os?.build || 0) >= 22000 || /Windows 11/i.test(productName) ? 'windows-11'
              : 'unknown'
  );
  return OS_GROUPS.find((group) => group.id === id) || OS_GROUPS[OS_GROUPS.length - 1];
}

function visibleAgents() {
  return osFilter === 'all'
    ? agents
    : agents.filter((record) => osGroup(record.agent.os).id === osFilter);
}

function renderOsFilter() {
  const host = $('#os-filter');
  if (!host) return;
  const counts = new Map();
  for (const record of agents) {
    const id = osGroup(record.agent.os).id;
    counts.set(id, (counts.get(id) || 0) + 1);
  }
  const entries = [{ id: 'all', label: `전체 ${agents.length}`, tone: 'blue' }]
    .concat(OS_GROUPS.filter((group) => counts.has(group.id) || group.id === osFilter)
      .map((group) => ({ ...group, label: `${group.label} ${counts.get(group.id) || 0}` })));
  host.innerHTML = entries.map((entry) =>
    `<button type="button" class="filter-chip${osFilter === entry.id ? ' active' : ''}" data-os-filter="${entry.id}">${escapeHtml(entry.label)}</button>`
  ).join('');
  host.querySelectorAll('button').forEach((button) => {
    button.addEventListener('click', () => {
      osFilter = normalizeOsFilterValue(button.dataset.osFilter);
      osFilterUnknown = false;
      writeDashboardUrl();
      renderOsFilter();
      renderAgents();
    });
  });
  updateDashboardFilterNotice(host);
}

function updateDashboardFilterNotice(host) {
  let note = $('#os-filter-note');
  if (!osFilterUnknown) {
    if (note) note.textContent = '';
    return;
  }
  if (!note) {
    note = el('div', 'muted small', UNKNOWN_FILTER_NOTICE);
    note.id = 'os-filter-note';
    host.insertAdjacentElement('afterend', note);
  }
  note.textContent = UNKNOWN_FILTER_NOTICE;
}

// ---------------- 필터 URL 상태 ----------------

function normalizeOsFilterValue(value) {
  const text = String(value ?? '').trim().toLowerCase();
  if (!text || text.length > FILTER_VALUE_MAX || !DASHBOARD_OS_IDS.has(text)) return 'all';
  return text;
}

function readDashboardFilters(search = location.search) {
  const params = new URLSearchParams(search);
  const values = params.getAll('os');
  const allowed = values.map(normalizeOsFilterValue).find((value) => value !== 'all');
  const os = values.length === 0 ? 'all' : (allowed || 'all');
  const unknown = values.some((value) => {
    const text = String(value ?? '').trim().toLowerCase();
    // 빈 값은 '없음'으로 보고 경고하지 않는다. 값이 있을 때만 허용 목록을 검사한다.
    return text !== '' && !DASHBOARD_OS_IDS.has(text);
  });
  return { os, unknown };
}

// 알 수 없는 파라미터는 보존하되, 비밀 키와 값은 절대 직렬화하지 않는다.
function safeFilterParams(search) {
  const source = new URLSearchParams(search || '');
  const safe = new URLSearchParams();
  for (const [key, value] of source.entries()) {
    if (SENSITIVE_KEY_PATTERN.test(key)) continue;
    if (SENSITIVE_KEY_PATTERN.test(value)) continue;
    if (value.length > FILTER_VALUE_MAX * 4) continue;
    safe.append(key, value);
  }
  return safe;
}

function dashboardFilterUrl(search = location.search) {
  const params = safeFilterParams(search);
  params.delete('os');
  if (osFilter !== 'all') params.set('os', osFilter);
  const query = params.size ? `?${params.toString()}` : '';
  return `${location.pathname}${query}${location.hash || ''}`;
}

function writeDashboardUrl() {
  try {
    history.replaceState(history.state, '', dashboardFilterUrl());
  } catch {}
}

function applyDashboardFilters(parsed, options = {}) {
  osFilter = normalizeOsFilterValue(parsed?.os);
  osFilterUnknown = parsed?.unknown === true;
  if (options.writeUrl) writeDashboardUrl();
  renderOsFilter();
  renderAgents();
}

function capabilitiesFor(records) {
  const groups = new Map();
  let supportsOverlayAny = false;
  let supportsOverlayAll = true;
  for (const record of records) {
    const os = record.agent.os || {};
    const group = osGroup(os);
    groups.set(group.id, (groups.get(group.id) || 0) + 1);
    const overlay = os.supportsOverlay ?? !os.isServerCore;
    if (overlay) supportsOverlayAny = true;
    else supportsOverlayAll = false;
  }
  if (records.length === 0) {
    supportsOverlayAny = false;
  }
  // supportsOverlay: 적어도 한 대라면 UI에서 선택 가능(서버가 OS별로 자동 조정).
  // 기능 업데이트는 모든 OS에서 선택 가능하다.
  return {
    count: records.length, groups,
    supportsOverlay: supportsOverlayAny, supportsOverlayAll,
  };
}

function renderOsMix(selector, capability) {
  const host = $(selector);
  if (!host) return;
  const parts = [...capability.groups.entries()].map(([id, count]) => {
    const group = OS_GROUPS.find((item) => item.id === id) || OS_GROUPS[OS_GROUPS.length - 1];
    return chip(`${group.label} ${count}대`, group.tone);
  });
  if (!capability.supportsOverlayAll) {
    parts.push('<div class="muted small">Server Core: 전체화면 오버레이가 OS별로 자동 비활성화됩니다.</div>');
  }
  host.innerHTML = parts.join(' ');
}

const fieldSel = (prefix, key) => `#${prefix}${POLICY_IDS[key]}`;
const capabilityForPrefix = (prefix) => prefix === 'p-' ? startCapability : agentPolicyCapability;

// 0도 유효한 값이다. 숫자가 아니거나 범위를 벗어나면 0~10으로 제한한다(기본 5).
function clampMaxReboots(value) {
  const parsed = Number(value);
  return Number.isFinite(parsed) ? Math.min(10, Math.max(0, Math.trunc(parsed))) : 5;
}

function readPolicyForm(prefix) {
  const checked = (key) => !!$(fieldSel(prefix, key))?.checked;
  return {
    includeSecurity: checked('security'),
    includeCritical: checked('critical'),
    includeImportant: checked('important'),
    includeOptional: checked('optional'),
    includeDrivers: checked('drivers'),
    includeDefinitionUpdates: checked('definitions'),
    includeFeatureUpdates: checked('feature'),
    getLatestUpdatesImmediately: checked('latestUpdates'),
    receiveOtherMicrosoftProductUpdates: checked('microsoftProducts'),
    maxRebootCount: clampMaxReboots($(fieldSel(prefix, 'maxReboots'))?.value),
    maxRuntimeHours: 12,
    pauseOnUserLogon: checked('pauseUser'),
    rebootPolicy: checked('rebootNever') ? 'never' : 'auto',
    rebootDelaySeconds: 60,
    preStartRebootNoticeSeconds:
      Number($(fieldSel(prefix, 'preStartRebootNotice'))?.value) || 30,
    shutdownAfterComplete: false,
    overlayEnabled: checked('overlay'),
    requireMaestroManualConfirmation: true,
    verifyRestoreMarkerAfterReboot: true,
  };
}

function writePolicyForm(prefix, policy) {
  const set = (key, value) => {
    const input = $(fieldSel(prefix, key));
    if (input && input.type === 'checkbox') input.checked = !!value;
  };
  set('security', policy.includeSecurity);
  set('critical', policy.includeCritical);
  set('important', policy.includeImportant);
  set('optional', policy.includeOptional);
  set('drivers', policy.includeDrivers);
  set('definitions', policy.includeDefinitionUpdates);
  set('feature', policy.includeFeatureUpdates);
  // 프리셋에는 최신 업데이트/타사 제품 값이 없으므로 프리셋 선택만으로 덮어쓰지 않는다.
  if (policy.getLatestUpdatesImmediately !== undefined) set('latestUpdates', policy.getLatestUpdatesImmediately);
  if (policy.receiveOtherMicrosoftProductUpdates !== undefined) set('microsoftProducts', policy.receiveOtherMicrosoftProductUpdates);
  set('overlay', policy.overlayEnabled);
  set('pauseUser', policy.pauseOnUserLogon);
  set('rebootNever', policy.rebootPolicy === 'never');
  const maxReboots = $(fieldSel(prefix, 'maxReboots'));
  if (maxReboots) maxReboots.value = policy.maxRebootCount ?? 5;
  // 프리셋에는 안내 시간 값이 없으므로, 프리셋 선택만으로 교사가 조정한 값을 덮어쓰지 않는다.
  const preStartRebootNotice = $(fieldSel(prefix, 'preStartRebootNotice'));
  if (preStartRebootNotice && policy.preStartRebootNoticeSeconds != null) {
    preStartRebootNotice.value = policy.preStartRebootNoticeSeconds;
  }
}

function applyPolicyCapabilities(prefix, capability) {
  capability = capability || {
    supportsOverlay: true, supportsOverlayAll: true,
  };
  const overlay = $(fieldSel(prefix, 'overlay'));
  if (overlay) {
    overlay.disabled = !capability.supportsOverlay;
    if (!capability.supportsOverlay) overlay.checked = false;
  }
  const feature = $(fieldSel(prefix, 'feature'));
  if (feature) {
    feature.disabled = false;
    feature.parentElement.title = '기능 업데이트(OS 업그레이드)는 필요할 때만 선택하세요. 기본값은 꺼짐입니다.';
  }
}

function updatePresetHint(prefix, id, capability) {
  const hint = $(`#${prefix}preset-hint`);
  if (!hint) return;
  const preset = POLICY_PRESETS[id] || POLICY_PRESETS.custom;
  let text = preset.hint;
  if (capability && !capability.supportsOverlayAll) {
    text = `${preset.hint} · 선택된 OS에서 지원되지 않는 옵션은 OS별로 자동 조정됩니다.`;
  }
  hint.textContent = text;
}

function markCustom(prefix) {
  const select = $(`#${prefix}preset`);
  if (select) select.value = 'custom';
  updatePresetHint(prefix, 'custom', capabilityForPrefix(prefix));
}

function setPolicyPreset(prefix, id, capability) {
  const preset = POLICY_PRESETS[id];
  if (!preset?.values) return;
  const values = preset.values;
  writePolicyForm(prefix, {
    includeSecurity: values.security,
    includeCritical: values.critical,
    includeImportant: values.important,
    includeOptional: values.optional,
    includeDrivers: values.drivers,
    includeDefinitionUpdates: values.definitions,
    includeFeatureUpdates: values.feature,
    overlayEnabled: values.overlay,
    pauseOnUserLogon: values.pauseUser,
    rebootPolicy: values.rebootNever ? 'never' : 'auto',
    maxRebootCount: values.maxReboots,
  });
  applyPolicyCapabilities(prefix, capability);
  const select = $(`#${prefix}preset`);
  if (select) select.value = id;
  updatePresetHint(prefix, id, capability);
}

function wirePolicyForm(prefix) {
  const select = $(`#${prefix}preset`);
  select?.addEventListener('change', () => {
    const id = select.value;
    if (id === 'custom') updatePresetHint(prefix, id, capabilityForPrefix(prefix));
    else setPolicyPreset(prefix, id, capabilityForPrefix(prefix));
  });
  for (const key of Object.keys(POLICY_IDS)) {
    $(fieldSel(prefix, key))?.addEventListener('change', () => markCustom(prefix));
  }
}

function formatTime(value) {
  if (!value) return '';
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return '';
  return date.toLocaleString('ko-KR', {
    month: '2-digit',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
    second: '2-digit',
  });
}

function ago(value) {
  if (!value) return '';
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return '';
  const seconds = Math.max(0, Math.round((Date.now() - date.getTime()) / 1000));
  if (seconds < 60) return `${seconds}초 전`;
  if (seconds < 3600) return `${Math.round(seconds / 60)}분 전`;
  if (seconds < 86400) return `${Math.round(seconds / 3600)}시간 전`;
  return `${Math.round(seconds / 86400)}일 전`;
}

function valueText(value) {
  return value === null || value === undefined || value === '' ? ABSENT : String(value);
}

function timeText(value) {
  return formatTime(value) || ABSENT;
}

function agoText(value) {
  return ago(value) || ABSENT;
}

function countSubText(value, suffix) {
  return value === null || value === undefined ? `${suffix} ${ABSENT}` : `${value}${suffix}`;
}

function isStale(lastSeen, now) {
  if (!lastSeen) return false;
  const seen = new Date(lastSeen).getTime();
  const base = new Date(now || Date.now()).getTime();
  if (Number.isNaN(seen) || Number.isNaN(base)) return false;
  return (base - seen) / 1000 > staleThresholdSeconds;
}

function staleAgentCount() {
  const now = overview.snapshotAt || Date.now();
  return agents.filter((record) => isStale(record.lastSeen, now)).length;
}

// ---------------- 렌더링 ----------------

function renderOverview() {
  const host = $('#stats');
  host.innerHTML = '';
  const staleCount = overview.staleCount ?? staleAgentCount();
  const cards = [
    ['등록된 PC', valueText(overview.agentCount), countSubText(overview.onlineCount, '대 온라인'), 'blue'],
    ['작업 중', valueText(overview.activeJobs), countSubText(overview.busyCount, '대 실행 중'), 'amber'],
    ['오래됨', valueText(staleCount), `체크인 ${staleThresholdSeconds}초 초과`, 'amber'],
    ['완료', valueText(overview.completedJobs), '누적 작업', 'green'],
    ['실패', valueText(overview.failedJobs), '확인 필요', 'red'],
  ];
  for (const [label, value, sub, tone] of cards) {
    const card = el('div', `stat stat-${tone}`);
    card.innerHTML = `<div class="stat-label">${escapeHtml(label)}</div>
      <div class="stat-value">${escapeHtml(value)}</div>
      <div class="stat-sub">${escapeHtml(sub)}</div>`;
    host.appendChild(card);
  }

  // 스냅샷 필드가 있는 서버에서는 그 값을, 구 버전에서는 마지막 성공 갱신 시각을 표시한다.
  const snapshotAt = overview.snapshotAt ?? lastRefreshAt;
  const meta = $('#snapshot-meta');
  if (meta) meta.textContent = `최종 갱신: ${timeText(snapshotAt)} · 오래됨: ${valueText(staleCount)}`;
}

function bulkScopeLabel() {
  return BULK_SCOPE_LABELS[bulkTargetScope] || BULK_SCOPE_LABELS.selected;
}

function bulkTargetRecords() {
  if (bulkTargetScope === 'all') return agents;
  if (bulkTargetScope === 'filtered') return visibleAgents();
  return agents.filter((record) => selected.has(record.agent.agentId));
}

function bulkTargetIds() {
  return bulkTargetRecords().map((record) => record.agent.agentId);
}

function bulkTargetSummary() {
  const records = bulkTargetRecords();
  return {
    records,
    total: records.length,
    online: records.filter((record) => record.online === true).length,
  };
}

function activeBulkJobRecords(action) {
  const targetIds = new Set(bulkTargetIds());
  const jobs = [];
  const seen = new Set();
  for (const record of agents) {
    if (!targetIds.has(record.agent.agentId)) continue;
    const job = record.telemetry?.currentJob;
    if (!job?.jobId || !isActiveJobState(job.state)) continue;
    const state = String(job.state || '').toLowerCase();
    if (action === 'pause' && state === 'paused') continue;
    if (action === 'resume' && state !== 'paused') continue;
    if (seen.has(job.jobId)) continue;
    seen.add(job.jobId);
    jobs.push(job);
  }
  return jobs;
}

let bulkBusy = false;

function setBulkBusy(busy) {
  bulkBusy = busy;
  document.querySelectorAll('#bulk-actions button').forEach((button) => {
    if (busy) button.disabled = true;
  });
  if (!busy) updateBulkActions();
}

function updateBulkActions() {
  const summary = bulkTargetSummary();
  const hasTargets = summary.total > 0;
  document.querySelectorAll('[data-bulk-action]').forEach((button) => {
    button.disabled = bulkBusy || !hasTargets;
  });

  const jobCounts = {
    pause: activeBulkJobRecords('pause').length,
    resume: activeBulkJobRecords('resume').length,
    cancel: activeBulkJobRecords('cancel').length,
    'force-stop': activeBulkJobRecords('force-stop').length,
  };
  document.querySelectorAll('[data-bulk-job-action]').forEach((button) => {
    button.disabled = bulkBusy || (jobCounts[button.dataset.bulkJobAction] || 0) === 0;
  });

  const targetCount = $('#bulk-target-count');
  if (targetCount) {
    targetCount.textContent = hasTargets
      ? `${bulkScopeLabel()} ${summary.total}대 · 온라인 ${summary.online}대 · 진행 중 ${jobCounts.cancel}개`
      : `${bulkScopeLabel()} 0대`;
  }
  const selectedCount = $('#bulk-selected-count');
  if (selectedCount) selectedCount.textContent = selected.size > 0 ? `선택 ${selected.size}대` : '';
}

function renderAgents() {
  updateBulkActions();
  const tbody = $('#agents-body');
  tbody.innerHTML = '';

  if (agents.length === 0) {
    tbody.innerHTML = `<tr><td colspan="8" class="empty">등록된 PC가 없습니다. 학생 PC에 서비스를 설치하고 LabManager 주소를 설정하세요.</td></tr>`;
    return;
  }

  const rows = visibleAgents();
  if (rows.length === 0) {
    tbody.innerHTML = `<tr><td colspan="8" class="empty">선택한 OS 필터에 해당하는 PC가 없습니다.</td></tr>`;
    $('#select-all').checked = false;
    $('#selected-count').textContent = selected.size > 0 ? `${selected.size}대 선택됨` : '';
    return;
  }

  for (const record of rows) {
    const agent = record.agent;
    const telemetry = record.telemetry || {};
    const online = record.online;
    const state = online ? telemetry.state || 'idle' : 'offline';
    const [label, tone] = stateInfo(state);
    const os = agent.os || {};
    // 종료된 작업은 "현재 작업"이 아니다. 최근 작업 목록에서만 표시한다.
    const job = isActiveJobState(telemetry.currentJob?.state) ? telemetry.currentJob : null;

    const tr = el('tr');
    if (selected.has(agent.agentId)) tr.classList.add('selected');

    const check = document.createElement('input');
    check.type = 'checkbox';
    check.checked = selected.has(agent.agentId);
    check.addEventListener('change', () => {
      if (check.checked) selected.add(agent.agentId);
      else selected.delete(agent.agentId);
      renderAgents();
    });

    const checkCell = el('td');
    checkCell.appendChild(check);
    tr.appendChild(checkCell);

    const nameCell = el('td');
    nameCell.innerHTML = `<div class="strong">${escapeHtml(agent.machineName)}</div>
      <div class="muted mono">${escapeHtml(agent.ipAddress || 'IP 주소 없음')}</div>`;
    tr.appendChild(nameCell);

    const stateCell = el('td');
    const probeFailed = telemetry.wuBusyProbeFailed;
    const wuChip = probeFailed === null || probeFailed === undefined
      ? ` ${chip(UNKNOWN, 'gray')}`
      : probeFailed ? ` ${chip('WU 확인 실패', 'red')}`
        : telemetry.wuBusy ? ` ${chip('WU 사용 중', 'red')}` : '';
    const pausedUntil = telemetry.windowsUpdatePausedUntil;
    const wuPaused = windowsPauseActive(record);
    const wuPauseChip = wuPaused
      ? ` ${chip(`WU 일시중지 ~${formatDate(pausedUntil)}`, 'purple')}`
      : '';
    const autoLogon = telemetry.autoLogon;
    const autoLogonChip = autoLogon?.configured
      ? ` ${chip('자동 로그온', 'purple')}`
      : autoLogon?.plaintextPasswordPresent
        ? ` ${chip('평문 암호', 'red')}`
        : '';
    stateCell.innerHTML = chip(label, tone) +
      (telemetry.userLoggedOn ? ` ${chip('사용자 로그온', 'amber')}` : '') + wuChip + wuPauseChip +
      autoLogonChip +
      `<div class="small">${integrityChips(record)}</div>`;
    tr.appendChild(stateCell);

    const jobCell = el('td');
    if (job) {
      const [jobLabel, jobTone] = jobStateInfo(job);
      jobCell.innerHTML = `${chip(jobLabel, jobTone)}
        <div class="progress mini"><div style="width:${Math.max(0, Math.min(100, Number(job.progressPercent) || 0))}%"></div></div>
        <div class="muted small">${escapeHtml(valueText(job.phase))}</div>`;
    } else {
      jobCell.innerHTML = '<span class="muted">-</span>';
    }
    tr.appendChild(jobCell);

    const osCell = el('td');
    const group = osGroup(os);
    const policyInfo = agentPolicies[agent.agentId];
    osCell.innerHTML = `<div class="small">${chip(group.label, group.tone)}</div>
      <div class="small">${escapeHtml(os.shortName || os.productName || '알 수 없음')}</div>
      <div class="muted small">${escapeHtml(valueText(os.versionString))}</div>
      <div class="muted small">${escapeHtml(agent.agentVersion ? '에이전트 v' + agent.agentVersion : '에이전트 버전 정보 없음')}</div>
      ${policyInfo?.hasOverride ? chip('개별 옵션', 'purple') + ' ' : ''}
      ${agent.maestroInstalled ? '<span class="small amber-text">Maestro 감지됨</span>' : ''}
      ${(agent.maestroDetectionFailed || telemetry.maestro?.detectionFailed) ? ` ${chip('Maestro 확인 실패', 'red')}` : ''}`;
    tr.appendChild(osCell);

    const freeCell = el('td');
    // 0MB는 실제 값(디스크 부족)이므로 물음표로 바꾸지 않는다.
    const freeMb = Number(telemetry.freeDiskMb);
    const freeText = Number.isFinite(freeMb) && freeMb >= 0
      ? `${(freeMb / 1024).toFixed(1)} GB`
      : '확인 불가';
    const laptopText = agent.isLaptop
      ? '노트북'
      : agent.laptopDetectionFailed ? '노트북 여부 확인 불가' : '데스크톱';
    freeCell.innerHTML = `<div class="small">${escapeHtml(freeText)}</div>
      <div class="muted small">${escapeHtml(laptopText)}</div>`;
    tr.appendChild(freeCell);

    const seenCell = el('td');
    const departed = record.integrity?.departed === true ||
      isStale(record.lastSeen, overview.snapshotAt || Date.now());
    const stale = departed ? ` ${chip('이탈', 'red')}` : '';
    const reason = departed
      ? `<div class="muted small">${escapeHtml(record.integrity?.departureReason || '체크인 없음')}</div>` : '';
    seenCell.innerHTML = `<div class="small">${online ? '온라인' : '오프라인'}${stale}</div>
      ${reason}
      <div class="muted small">${escapeHtml(timeText(record.lastSeen))} · ${escapeHtml(agoText(record.lastSeen))}</div>`;
    tr.appendChild(seenCell);

    const actionCell = el('td');
    actionCell.className = 'actions';
    actionCell.appendChild(actionButton('WoL', () => wakeAgent(agent), !online));
    actionCell.appendChild(actionButton('옵션', () => openAgentPolicyDialog(agent)));
    actionCell.appendChild(actionButton('설치 내역', () => openInstalledUpdates(agent)));
    actionCell.appendChild(actionButton(
      wuPaused ? 'WU 재개' : 'WU 일시중지',
      () => wuPaused ? resumeWindowsUpdate(record) : pauseWindowsUpdate(record)));
    actionCell.appendChild(actionButton('자동 로그온', () => openAutoLogonDialog(record)));
    actionCell.appendChild(actionButton('업데이트', () => openStartDialog([agent.agentId])));
    actionCell.appendChild(actionButton('앱 업데이트', () => updateAgents([agent.agentId])));
    actionCell.appendChild(actionButton('명령 이력', () => openCommandsDialog(agent)));
    actionCell.appendChild(actionButton('원인', () => openDiagnosis(agent)));
    actionCell.appendChild(actionButton('서비스 재시작', () => restartAgentService(agent)));
    actionCell.appendChild(actionButton('진단', () => collectDiagnostics([agent.agentId])));
    actionCell.appendChild(actionButton('진단 파일', () => openLatestDiagnostics(agent)));
    actionCell.appendChild(actionButton('해제', () => unlockAgent(agent)));
    actionCell.appendChild(actionButton('재부팅', () => rebootAgent(agent)));
    actionCell.appendChild(actionButton('종료', () => shutdownAgent(agent)));
    tr.appendChild(actionCell);

    tbody.appendChild(tr);
  }

  const selectAll = $('#select-all');
  selectAll.checked = rows.length > 0 && rows.every((a) => selected.has(a.agent.agentId));
  $('#selected-count').textContent = selected.size > 0 ? `${selected.size}대 선택됨` : '';
}

function actionButton(label, handler, disabled = false, style = '') {
  const button = el('button', `btn btn-mini${style ? ` btn-${style}` : ''}`, label);
  button.disabled = disabled;
  button.addEventListener('click', async () => {
    try {
      await handler();
    } catch (error) {
      toast(error.message || '오류가 발생했습니다.', 'error');
    }
  });
  return button;
}

function renderJobs() {
  const tbody = $('#jobs-body');
  tbody.innerHTML = '';

  if (jobs.length === 0) {
    tbody.innerHTML = `<tr><td colspan="6" class="empty">작업 기록이 없습니다.</td></tr>`;
    return;
  }

  for (const record of jobs) {
    const job = record.summary;
    const [label, tone] = jobStateInfo(job);
    // 일시중지는 진행 중이 아니다. 애니메이션은 실제로 돌고 있을 때만 보여 준다.
    const working = isActiveJobState(job.state) &&
      String(job.state || '').toLowerCase() !== 'paused';
    const workingDot = working ? '<span class="work-dot" title="작업 진행 중"></span>' : '';
    const tr = el('tr');

    const pcCell = el('td');
    pcCell.innerHTML = `<div class="strong">${escapeHtml(record.machineName || job.agentName || '')}</div>
      <div class="muted small mono">${escapeHtml(job.jobId)}</div>`;
    tr.appendChild(pcCell);

    const stateCell = el('td');
    const dryRun = job.isDryRun === null || job.isDryRun === undefined
      ? ` ${chip(UNKNOWN, 'gray')}` : job.isDryRun ? ` ${chip('DRY RUN', 'purple')}` : '';
    stateCell.innerHTML = `${chip(label, tone)}${workingDot}${dryRun}
      <div class="muted small">${escapeHtml(valueText(job.phase))}</div>`;
    tr.appendChild(stateCell);

    const percentText = job.progressPercent === null || job.progressPercent === undefined
      ? ABSENT : `${job.progressPercent}%`;
    const installedText = job.installedItems === null || job.installedItems === undefined ||
      job.totalItems === null || job.totalItems === undefined
      ? ABSENT : `${job.installedItems}/${job.totalItems}`;
    const progressCell = el('td');
    progressCell.innerHTML = `<div class="progress${working ? ' working' : ''}"><div style="width:${Math.max(0, Math.min(100, Number(job.progressPercent) || 0))}%"></div></div>
      <div class="muted small">${escapeHtml(percentText)} · 설치 ${escapeHtml(installedText)}</div>`;
    tr.appendChild(progressCell);

    const rebootText = job.rebootCount === null || job.rebootCount === undefined ||
      job.maxRebootCount === null || job.maxRebootCount === undefined
      ? ABSENT : `${job.rebootCount}/${job.maxRebootCount}`;
    const attentionFlag = job.requiresMaestroAttention;
    const attentionText = attentionFlag === null || attentionFlag === undefined
      ? UNKNOWN : attentionFlag ? 'Maestro 확인 필요' : '';
    const rebootCell = el('td');
    rebootCell.innerHTML = `<div class="small">${escapeHtml(rebootText)}</div>
      <div class="muted small">${escapeHtml(attentionText)}</div>`;
    tr.appendChild(rebootCell);

    const timeCell = el('td');
    timeCell.innerHTML = `<div class="small">${escapeHtml(timeText(job.updatedAt))}</div>
      <div class="muted small">${escapeHtml(agoText(job.updatedAt))}</div>`;
    tr.appendChild(timeCell);

    const actionCell = el('td');
    actionCell.className = 'actions';
    actionCell.appendChild(actionButton('상세', () => openJobDetail(job.jobId)));
    if (!job.isTerminal) {
      if (job.state === 'paused') {
        actionCell.appendChild(actionButton('재개', () => jobCommand(job, 'resume')));
      } else {
        actionCell.appendChild(actionButton('일시중지', () => jobCommand(job, 'pause')));
      }
      actionCell.appendChild(actionButton('취소', () => jobCommand(job, 'cancel')));
      actionCell.appendChild(actionButton('강제 중단', () => jobCommand(job, 'force-stop'), false, 'danger'));
    }
    if (job.requiresMaestroAttention) {
      actionCell.appendChild(actionButton('Maestro 확인', () => openJobDetail(job.jobId)));
    }
    tr.appendChild(actionCell);

    tbody.appendChild(tr);
  }
}

async function clearLogs() {
  if (!confirm(
    '감사 로그와 작업 전환 이력을 지금 모두 지울까요?\n' +
    '이 작업은 되돌릴 수 없습니다. 진행 중 작업의 상태는 유지됩니다.')) return;
  const button = $('#audit-clear-button');
  if (button) button.disabled = true;
  try {
    const result = await api('/api/admin/logs/clear', { method: 'POST' });
    setError('');
    toast(result?.message || '로그를 정리했습니다.', 'success');
    await refresh();
  } catch (error) {
    setError(`로그 정리 오류: ${error.message}`);
  } finally {
    if (button) button.disabled = false;
  }
}

async function clearJobHistory() {
  if (!confirm(
    '완료·실패·취소된 업데이트 작업 이력을 모두 지울까요?\n' +
    '진행 중 작업은 유지됩니다. 이 작업은 되돌릴 수 없습니다.')) return;
  const button = $('#jobs-clear-button');
  if (button) button.disabled = true;
  try {
    const result = await api('/api/admin/jobs/clear', { method: 'POST' });
    setError('');
    toast(result?.message || '작업 이력을 정리했습니다.', 'success');
    await refresh();
  } catch (error) {
    setError(`작업 이력 정리 오류: ${error.message}`);
  } finally {
    if (button) button.disabled = false;
  }
}

// 감사 로그 필터 입력. 키는 API 쿼리 이름과 1:1로 맞춘다.
const AUDIT_FILTER_FIELDS = [
  ['action', '#audit-filter-action'],
  ['actor', '#audit-filter-actor'],
  ['target', '#audit-filter-target'],
  ['from', '#audit-filter-from'],
  ['to', '#audit-filter-to'],
];
const AUDIT_PAGE_LIMIT = '60';
const AUDIT_CSV_LIMIT = '5000';
let auditFilterTimer = null;

function readAuditFilters() {
  const params = new URLSearchParams({ limit: AUDIT_PAGE_LIMIT });
  for (const [key, selector] of AUDIT_FILTER_FIELDS) {
    const value = ($(selector)?.value || '').trim();
    if (value) params.set(key, value);
  }
  return params;
}

function hasAuditFilters() {
  return AUDIT_FILTER_FIELDS.some(([, selector]) => ($(selector)?.value || '').trim() !== '');
}

function resetAuditFilters() {
  for (const [, selector] of AUDIT_FILTER_FIELDS) {
    const field = $(selector);
    if (field) field.value = '';
  }
}

function scheduleAuditRefresh() {
  if (auditFilterTimer) clearTimeout(auditFilterTimer);
  auditFilterTimer = setTimeout(() => {
    auditFilterTimer = null;
    refresh();
  }, 300);
}

function dateStamp() {
  return new Date().toISOString().slice(0, 10);
}

// 앱 모드 창에서는 window.open이 막힐 수 있고, 선택적 관리자 인증에서는
// 링크 이동에 토큰 헤더를 붙일 수 없으므로 fetch로 받아 로컬 Blob 링크로 내려받는다.
async function downloadFile(url, fileName) {
  try {
    const response = await UaAdminAuth.adminFetch(url, { cache: 'no-store' });
    if (!response.ok) {
      let message = `다운로드 실패 (${response.status})`;
      try {
        const body = await response.json();
        const messages = [...new Set([body.error, ...(body.errors || [])].filter(Boolean))];
        message = messages.length > 0 ? messages.join(' / ') : message;
      } catch {}
      const error = new Error(message);
      error.unauthorized = response.status === 401;
      throw error;
    }
    const blob = await response.blob();
    const objectUrl = URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.href = objectUrl;
    link.download = fileName;
    document.body.appendChild(link);
    link.click();
    link.remove();
    setTimeout(() => URL.revokeObjectURL(objectUrl), 1000);
  } catch (error) {
    if (!error?.unauthorized) {
      toast(error?.message || '다운로드에 실패했습니다.', 'error');
    }
  }
}

function downloadAuditCsv() {
  const params = readAuditFilters();
  params.set('limit', AUDIT_CSV_LIMIT);
  params.set('format', 'csv');
  downloadFile(`/api/admin/audit?${params}`, `audit-log-${dateStamp()}.csv`);
}

function renderAudit() {
  const host = $('#audit-list');
  host.innerHTML = '';
  if (audit.length === 0) {
    host.innerHTML = `<div class="empty">${hasAuditFilters() ? '조건에 맞는 감사 로그가 없습니다.' : '감사 로그가 없습니다.'}</div>`;
    return;
  }

  for (const entry of audit) {
    const row = el('div', 'audit-row');
    row.innerHTML = `<div class="audit-time">${escapeHtml(formatTime(entry.timestamp))}</div>
      <div class="audit-main"><span class="mono small">${escapeHtml(entry.action)}</span>
      <span class="muted small"> ${escapeHtml(entry.actor)} → ${escapeHtml(entry.target)}</span>
      <div class="small">${escapeHtml(entry.detail)}</div></div>`;
    host.appendChild(row);
  }
}

// ---------------- 데이터 ----------------

async function refresh() {
  try {
    const [agentsData, policiesData, jobsData, overviewData, auditData] = await Promise.all([
      api('/api/admin/agents'),
      api('/api/admin/agents/policies'),
      api('/api/admin/jobs?limit=60'),
      api('/api/admin/overview'),
      api(`/api/admin/audit?${readAuditFilters()}`),
    ]);
    agents = agentsData || [];
    agentPolicies = Object.fromEntries((policiesData || []).map((item) => [item.agentId, item]));
    jobs = jobsData || [];
    overview = overviewData || {};
    if (Number.isFinite(overview.staleThresholdSeconds) && overview.staleThresholdSeconds > 0) {
      staleThresholdSeconds = overview.staleThresholdSeconds;
    }
    audit = auditData || [];
    lastRefreshAt = new Date().toISOString();
    setError('');
    renderOverview();
    renderOsFilter();
    renderAgents();
    if (!$('#agent-register-modal')?.classList.contains('hidden')) {
      agentRegisterRecords = agents;
      renderAgentRegisterList();
    }
    renderJobs();
    renderAudit();
    if (openJobId) await refreshJobDetail(openJobId, true);
    // 첫 성공 이후 백그라운드에서 GitHub Releases를 확인한다(30분 간격).
    maybeCheckForUpdates(false);
  } catch (error) {
    if (!error?.unauthorized) {
      setError(`서버 연결 오류: ${error.message}`);
    }
  }
}

async function refreshJobDetail(jobId, silent = false) {
  try {
    const detail = await api(`/api/admin/jobs/${encodeURIComponent(jobId)}`);
    openJobId = jobId;
    renderJobDetail(detail);
    if (!silent) $('#detail-modal').classList.remove('hidden');
  } catch (error) {
    if (!silent) toast(error.message, 'error');
  }
}

// 모니터의 작업 상세 링크(/?job=<id>)로 열었을 때 해당 작업 상세를 띄운다.
function consumeDeepLink() {
  if (!pendingJobId) return;
  const jobId = pendingJobId;
  pendingJobId = null;
  refreshJobDetail(jobId);
}

// ---------------- 동작 ----------------

async function openAgentRegisterDialog() {
  $('#agent-register-modal')?.classList.remove('hidden');
  const filter = $('#agent-register-filter');
  if (filter) filter.value = '';
  await reloadAgentRegisterList();
}

async function reloadAgentRegisterList() {
  try {
    agentRegisterRecords = (await api('/api/admin/agents')) || [];
  } catch (error) {
    toast(error.message || '에이전트 목록을 불러오지 못했습니다.', 'error');
    renderAgentRegisterList();
    return;
  }
  renderAgentRegisterList();
}

function agentRegisterMatches(record, query) {
  const q = String(query || '').trim().toLowerCase();
  if (!q) return true;
  const agent = record?.agent || {};
  return [agent.machineName, agent.agentId, agent.ipAddress]
    .filter(Boolean)
    .some((value) => String(value).toLowerCase().includes(q));
}

function renderAgentRegisterList() {
  const list = $('#agent-register-list');
  if (!list) return;
  const all = agentRegisterRecords || [];
  const query = $('#agent-register-filter')?.value || '';
  const rows = all.filter((record) => agentRegisterMatches(record, query));
  const onlineCount = all.filter((record) => record.online === true).length;
  const summary = $('#agent-register-summary');
  if (summary) {
    summary.textContent = `등록 ${all.length}대 · 온라인 ${onlineCount}대 · 오프라인 ${all.length - onlineCount}대`;
  }
  const filterCount = $('#agent-register-filter-count');
  if (filterCount) {
    filterCount.textContent = query.trim() ? `${rows.length}대 표시 / 전체 ${all.length}대` : '';
  }

  list.innerHTML = '';
  if (all.length === 0) {
    list.innerHTML = '<div class="empty">등록된 PC가 없습니다. 학생 PC에 서비스를 설치하고 LabManager 주소를 설정하세요.</div>';
    return;
  }
  if (rows.length === 0) {
    list.innerHTML = '<div class="empty">검색 조건에 맞는 PC가 없습니다.</div>';
    return;
  }

  for (const record of rows) {
    const agent = record.agent || {};
    const telemetry = record.telemetry || {};
    const os = agent.os || {};
    const online = record.online === true;
    const busy = agentRegisterBusyId === agent.agentId;
    const [stateLabel, stateTone] = stateInfo(online ? telemetry.state || 'idle' : 'offline');
    const departed = record.integrity?.departed === true ||
      isStale(record.lastSeen, overview.snapshotAt || Date.now());

    const row = el('div', 'item-row register-row');
    const info = el('div', 'register-main');
    info.innerHTML = `<div class="strong">${escapeHtml(agent.machineName || '이름 없음')} ${chip(stateLabel, stateTone)}${departed ? ` ${chip('이탈', 'red')}` : ''}</div>
      <div class="muted small mono">${escapeHtml(agent.agentId || '')}${agent.ipAddress ? ` · ${escapeHtml(agent.ipAddress)}` : ''}</div>
      <div class="muted small">${escapeHtml(os.shortName || os.productName || 'OS 정보 없음')}${agent.agentVersion ? ` · 에이전트 v${escapeHtml(agent.agentVersion)}` : ''}</div>`;
    const seen = el('div', 'register-seen small');
    seen.innerHTML = `<div>${escapeHtml(timeText(record.lastSeen))}</div>
      <div class="muted">${escapeHtml(agoText(record.lastSeen))}</div>`;
    const actions = el('div', 'register-actions');
    const button = el('button', 'btn btn-mini btn-danger', busy ? '해제 중...' : '등록 해제');
    button.disabled = agentRegisterBusyId !== null;
    button.title = '이 PC를 등록 목록에서 해제합니다. 학생 PC의 에이전트 서비스는 제거되지 않습니다.';
    button.addEventListener('click', async () => {
      try {
        await unregisterAgent(record);
      } catch (error) {
        toast(error.message || '등록 해제에 실패했습니다.', 'error');
      }
    });
    actions.appendChild(button);
    row.append(info, seen, actions);
    list.appendChild(row);
  }
}

async function unregisterAgent(record) {
  const agent = record?.agent || {};
  const agentId = agent.agentId || '';
  if (!agentId) return;
  const name = agent.machineName || agentId;
  const message = [
    `${name} (${agentId}) PC를 등록 목록에서 해제합니다.`,
    '',
    '· 이 PC의 개별 업데이트 옵션, 무결성 기준선, 설치 업데이트 목록,',
    '  아직 전달되지 않은 명령과 예약된 단계적 롤아웃이 함께 정리됩니다.',
    '· 완료된 작업 이력과 감사 로그는 보존됩니다.',
    '· 학생 PC에 설치된 에이전트 서비스는 제거되지 않으며,',
    '  서비스가 계속 실행 중이면 다음 체크인에 다시 등록됩니다.',
    '',
    '계속할까요?',
  ].join('\n');
  if (!confirm(message)) return;

  agentRegisterBusyId = agentId;
  renderAgentRegisterList();
  try {
    await api(`/api/admin/agents/${encodeURIComponent(agentId)}`, { method: 'DELETE' });
  } catch (error) {
    agentRegisterBusyId = null;
    await reloadAgentRegisterList();
    throw error;
  }
  agentRegisterRecords = agentRegisterRecords.filter(
    (item) => (item.agent?.agentId || '') !== agentId);
  selected.delete(agentId);
  toast(`${name} PC의 등록을 해제했습니다.`);
  await refresh();
  agentRegisterBusyId = null;
  renderAgentRegisterList();
}

async function wakeAgent(agent) {
  const result = await api(`/api/admin/agents/${encodeURIComponent(agent.agentId)}/wake`, {
    method: 'POST',
  });
  const sent = (result.results || []).filter((r) => r.sent).length;
  toast(sent > 0 ? `${agent.machineName}: WoL 패킷 ${sent}건 전송` : '전송할 MAC 주소가 없거나 실패했습니다.', sent > 0 ? 'success' : 'error');
}

async function updateAgents(agentIds) {
  if (!agentIds || agentIds.length === 0) {
    toast('먼저 대상 PC를 선택하거나 적용 대상을 바꾸세요.', 'error');
    return;
  }

  const info = await api('/api/admin/update?product=agent&force=true');
  if (!info?.checkSucceeded || !info.assetUrl || !info.assetName) {
    toast(`최신 에이전트 설치 파일을 확인할 수 없습니다.${info?.error ? ` ${info.error}` : ''}`, 'error');
    return;
  }

  if (!confirm(
    `대상 ${agentIds.length}대의 에이전트를 ${info.latestVersion}으로 원격 업데이트할까요?\n\n` +
    `설치 파일: ${info.assetName}\n` +
    '각 PC는 다음 체크인 때 다운로드 후 설치하며 서비스가 재시작됩니다. PC는 재부팅되지 않습니다.\n' +
    '학생 PC에 사용자가 로그온해 있으면 사용자에게 확인을 먼저 묻고, 응답이 없으면 보류합니다. ' +
    '로그온 사용자가 없으면 바로 설치합니다.')) {
    return;
  }

  const result = await api('/api/admin/agents/update', {
    method: 'POST',
    body: JSON.stringify({ agentIds, requireUserConfirmation: true }),
  });
  const queued = (result.results || []).filter((r) => r.status === 'queued').length;
  const skipped = (result.results || []).filter((r) => r.status !== 'queued');
  if (queued > 0) {
    toast(`${queued}대에 업데이트 명령을 보냈습니다. (${info.latestVersion})`, 'success');
  }
  for (const item of skipped) {
    toast(`${item.machineName || item.agentId}: ${item.message || '건너뜀'}`, 'error');
  }
  if (queued === 0 && skipped.length === 0) {
    toast('업데이트할 PC가 없습니다.', 'error');
  }
  await refresh();
}

async function unlockAgent(agent) {
  await api(`/api/admin/agents/${encodeURIComponent(agent.agentId)}/unlock`, { method: 'POST' });
  toast(`${agent.machineName}: 입력 잠금 해제 명령을 보냈습니다.`, 'success');
}

async function restartAgentService(agent) {
  if (!confirm(`${agent.machineName} PC의 에이전트 서비스를 재시작할까요?\n재시작 중 잠시 체크인이 끊길 수 있습니다.`)) return;
  await api(`/api/admin/agents/${encodeURIComponent(agent.agentId)}/restart-service`, { method: 'POST' });
  toast(`${agent.machineName}: 서비스 재시작 명령을 보냈습니다.`, 'success');
  await refresh();
}

let commandsAgent = null;
let diagnosisAgent = null;
let diagnosticsAgent = null;
let diagnosticsFiles = [];
let diagnosticsSelectedFile = '';

const DIAGNOSIS_LABELS = { critical: '심각', warning: '주의', info: '정보' };
const DIAGNOSIS_TONES = { critical: 'red', warning: 'amber', info: 'gray' };

// "왜 멈췄나"를 서버 판정으로 보여준다. 읽기 전용이며 명령을 보내지 않는다.
async function openDiagnosis(agent) {
  if (!agent || !agent.agentId) return;
  diagnosisAgent = agent;
  $('#diagnosis-modal')?.classList.remove('hidden');
  $('#diagnosis-title').textContent = `정체 원인 · ${agent.machineName || agent.agentId}`;
  await reloadDiagnosis();
}

async function reloadDiagnosis() {
  if (!diagnosisAgent) return;
  const summary = $('#diagnosis-summary');
  const host = $('#diagnosis-findings');
  if (!summary || !host) return;
  host.innerHTML = '<div class="empty">불러오는 중...</div>';
  try {
    const data = await api(`/api/admin/agents/${encodeURIComponent(diagnosisAgent.agentId)}/diagnosis`);
    const findings = Array.isArray(data.findings) ? data.findings : [];
    const counts = { critical: 0, warning: 0, info: 0 };
    for (const finding of findings) {
      const key = String(finding.severity || 'info').toLowerCase();
      if (counts[key] !== undefined) counts[key] += 1;
    }

    summary.innerHTML = `
      <div class="detail-row"><span>PC</span><span>${escapeHtml(data.machineName || diagnosisAgent.machineName || '')}</span></div>
      <div class="detail-row"><span>연결</span><span>${data.online ? chip('온라인', 'green') : chip('오프라인', 'red')} · 마지막 체크인 ${escapeHtml(timeText(data.lastSeen))}</span></div>
      <div class="detail-row"><span>작업</span><span>${escapeHtml(valueText(data.jobStateLabel))}${data.jobId ? ` · ${escapeHtml(data.jobId)}` : ''}</span></div>
      <div class="detail-row"><span>판정</span><span>${chip(`심각 ${counts.critical}`, counts.critical ? 'red' : 'gray')} ${chip(`주의 ${counts.warning}`, counts.warning ? 'amber' : 'gray')} ${chip(`정보 ${counts.info}`, 'gray')}</span></div>
      <div class="muted small">${escapeHtml(timeText(data.generatedAt))} 기준 · 읽기 전용 진단</div>`;

    host.innerHTML = '';
    if (findings.length === 0) {
      host.innerHTML = '<div class="empty">진단 항목이 없습니다.</div>';
      return;
    }

    for (const finding of findings) {
      const severity = String(finding.severity || 'info').toLowerCase();
      const row = el('div', 'diagnosis-row');
      row.innerHTML = `<div class="diagnosis-head">${chip(DIAGNOSIS_LABELS[severity] || severity, DIAGNOSIS_TONES[severity] || 'gray')} <strong>${escapeHtml(finding.title || '')}</strong></div>
        <div class="small">${escapeHtml(finding.detail || '')}</div>
        ${finding.action ? `<div class="muted small">→ ${escapeHtml(finding.action)}</div>` : ''}`;
      host.appendChild(row);
    }
  } catch (error) {
    host.innerHTML = '';
    host.appendChild(el('div', 'empty', error.message || '진단을 불러오지 못했습니다.'));
  }
}

// 서버는 enum을 camelCase 문자열로 보내지만, 숫자로 오는 경우도 방어한다.
function commandStatusKey(command) {
  const status = command.status;
  if (typeof status === 'string') return status.toLowerCase();
  return status === 0 ? 'pending' : status === 1 ? 'delivered' : '';
}

const COMMAND_STATUS_LABELS = {
  pending: '대기',
  delivered: '전달됨',
  succeeded: '성공',
  failed: '실패',
  expired: '만료',
  rejected: '거부',
};

function commandStatusLabel(command) {
  return COMMAND_STATUS_LABELS[commandStatusKey(command)] || UNKNOWN;
}

function commandsStatusFilterValue() {
  return $('#commands-status-filter')?.value || 'active';
}

async function openCommandsDialog(agent) {
  commandsAgent = agent;
  $('#commands-modal')?.classList.remove('hidden');
  $('#commands-title').textContent = `명령 이력 · ${agent.machineName || ''}`;
  $('#commands-pc').textContent = agent.machineName || agent.agentId;
  const select = $('#commands-status-filter');
  if (select) select.value = 'active';
  await reloadCommands();
}

function downloadCommandsCsv() {
  if (!commandsAgent) return;
  const params = new URLSearchParams({
    status: commandsStatusFilterValue(),
    limit: '5000',
    format: 'csv',
  });
  const agentSegment = String(commandsAgent.agentId || '').replace(/[^A-Za-z0-9_-]/g, '_') || 'unknown';
  downloadFile(
    `/api/admin/agents/${encodeURIComponent(commandsAgent.agentId)}/commands?${params}`,
    `commands-${agentSegment}-${dateStamp()}.csv`);
}

async function reloadCommands() {
  const list = $('#commands-list');
  if (!list || !commandsAgent) return;
  list.innerHTML = '<div class="empty">불러오는 중...</div>';
  try {
    // 상태 필터는 서버에서 적용한다(active=대기+전달됨). 전달된 명령은 에이전트가 이미 실행 중일 수
    // 있어 취소할 수 없지만(서버도 대기만 허용), 현재 무엇이 실행 중인지 보이도록 함께 표시한다.
    const params = new URLSearchParams({ status: commandsStatusFilterValue(), limit: '200' });
    const commands = await api(`/api/admin/agents/${encodeURIComponent(commandsAgent.agentId)}/commands?${params}`);
    const rows = Array.isArray(commands) ? commands : [];
    list.innerHTML = '';
    if (rows.length === 0) {
      list.innerHTML = '<div class="empty">조건에 맞는 명령이 없습니다.</div>';
      return;
    }
    for (const command of rows) {
      const isPending = commandStatusKey(command) === 'pending';
      const row = el('div', 'item-row');
      row.appendChild(el('div', 'small',
        `${command.type} · ${timeText(command.createdAt)} (${command.issuedBy || ''})`));
      row.appendChild(el('span', 'muted small', commandStatusLabel(command)));
      if (isPending) {
        row.appendChild(actionButton('취소', () => cancelCommand(command)));
      }
      list.appendChild(row);
    }
  } catch (error) {
    list.innerHTML = '';
    list.appendChild(el('div', 'empty', error.message || '명령을 불러오지 못했습니다.'));
  }
}

async function cancelCommand(command) {
  if (!commandsAgent) return;
  if (!confirm(`${commandsAgent.machineName}: ${command.type} 명령을 취소할까요?`)) return;
  try {
    await api(`/api/admin/agents/${encodeURIComponent(commandsAgent.agentId)}/commands/${encodeURIComponent(command.commandId)}/cancel`, { method: 'POST' });
    toast('명령을 취소했습니다.', 'success');
  } catch (error) {
    toast(error.message || '명령을 취소하지 못했습니다.', 'error');
  }
  await reloadCommands();
}

async function collectDiagnostics(agentIds) {
  if (!agentIds || agentIds.length === 0) {
    toast('먼저 대상 PC를 선택하거나 적용 대상을 바꾸세요.', 'error');
    return;
  }
  let succeeded = 0;
  const failures = [];
  for (const agentId of agentIds) {
    try {
      await api(`/api/admin/agents/${encodeURIComponent(agentId)}/commands`, {
        method: 'POST',
        body: JSON.stringify({ type: 'collectDiagnostics' }),
      });
      succeeded++;
    } catch (error) {
      failures.push(error.message || '실패');
    }
  }
  if (succeeded > 0) {
    toast(`진단 수집: ${succeeded}대에 요청했습니다.` +
      (failures.length ? ` (${failures.length}대 실패: ${failures[0]})` : ''), 'success');
  } else {
    toast(`진단 수집 실패: ${failures[0] || '요청할 PC가 없습니다.'}`, 'error');
  }
  await refresh();
}

function diagnosticsSizeText(bytes) {
  const value = Number(bytes);
  if (!Number.isFinite(value) || value < 0) return ABSENT;
  if (value < 1024) return `${value} B`;
  if (value < 1024 * 1024) return `${(value / 1024).toFixed(1)} KB`;
  return `${(value / 1024 / 1024).toFixed(1)} MB`;
}

function downloadDiagnosticsFile(fileName) {
  if (!diagnosticsAgent || !fileName) return;
  downloadFile(
    `/api/admin/agents/${encodeURIComponent(diagnosticsAgent.agentId)}/diagnostics/${encodeURIComponent(fileName)}`,
    fileName);
}

async function openLatestDiagnostics(agent) {
  diagnosticsAgent = agent;
  diagnosticsFiles = [];
  diagnosticsSelectedFile = '';
  $('#diagnostics-modal')?.classList.remove('hidden');
  $('#diagnostics-title').textContent = `진단 파일 · ${agent.machineName || agent.agentId}`;
  await reloadDiagnosticsList(true);
}

async function reloadDiagnosticsList(autoPreview = false) {
  if (!diagnosticsAgent) return;
  const list = $('#diagnostics-list');
  const preview = $('#diagnostics-preview');
  if (!list || !preview) return;
  list.innerHTML = '<div class="empty">불러오는 중...</div>';
  preview.innerHTML = '';
  try {
    const files = await api(`/api/admin/agents/${encodeURIComponent(diagnosticsAgent.agentId)}/diagnostics`);
    diagnosticsFiles = Array.isArray(files) ? files : [];
    diagnosticsSelectedFile = '';
    list.innerHTML = '';
    if (diagnosticsFiles.length === 0) {
      list.innerHTML = '<div class="empty">보관된 진단 파일이 없습니다. 먼저 진단을 수집하세요.</div>';
      return;
    }
    for (const file of diagnosticsFiles) {
      const row = el('div', 'item-row diagnostics-item');
      const info = el('div');
      info.appendChild(el('div', 'small mono', file.fileName || ''));
      info.appendChild(el('div', 'muted small',
        `${diagnosticsSizeText(file.sizeBytes)} · ${timeText(file.updatedAt)}`));
      row.appendChild(info);
      const buttons = el('div', 'diagnostics-actions');
      buttons.appendChild(actionButton('미리보기', () => loadDiagnosticsPreview(file.fileName)));
      buttons.appendChild(actionButton('다운로드', () => downloadDiagnosticsFile(file.fileName)));
      row.appendChild(buttons);
      list.appendChild(row);
    }
    if (autoPreview) await loadDiagnosticsPreview(diagnosticsFiles[0].fileName);
  } catch (error) {
    diagnosticsFiles = [];
    list.innerHTML = '';
    list.appendChild(el('div', 'empty', error.message || '진단 파일 목록을 불러오지 못했습니다.'));
  }
}

async function loadDiagnosticsPreview(fileName) {
  if (!diagnosticsAgent || !fileName) return;
  diagnosticsSelectedFile = fileName;
  const host = $('#diagnostics-preview');
  if (!host) return;
  host.innerHTML = '<div class="empty">미리보기를 불러오는 중...</div>';
  try {
    const data = await api(`/api/admin/agents/${encodeURIComponent(diagnosticsAgent.agentId)}/diagnostics/${encodeURIComponent(fileName)}/preview`);
    if (diagnosticsSelectedFile !== fileName) return;
    renderDiagnosticsPreview(data);
  } catch (error) {
    if (diagnosticsSelectedFile !== fileName) return;
    host.innerHTML = '';
    host.appendChild(el('div', 'empty', error.message || '진단 파일을 미리보지 못했습니다.'));
  }
}

function renderDiagnosticsPreview(data) {
  const host = $('#diagnostics-preview');
  if (!host) return;
  const entries = Array.isArray(data.entries) ? data.entries : [];
  host.innerHTML = '';
  const summary = el('div', 'detail-block');
  summary.innerHTML = `
    <div class="detail-row"><span>파일</span><span class="mono">${escapeHtml(data.fileName || '')}</span></div>
    <div class="detail-row"><span>크기</span><span>${escapeHtml(diagnosticsSizeText(data.fileSizeBytes))}</span></div>
    <div class="detail-row"><span>기록</span><span>${escapeHtml(timeText(data.updatedAt))}</span></div>
    <div class="detail-row"><span>항목</span><span>${escapeHtml(String(entries.length))}개${data.entriesTruncated ? ' (앞부분만 표시)' : ''}</span></div>`;
  host.appendChild(summary);

  if (entries.length === 0) {
    host.appendChild(el('div', 'empty', 'ZIP 안에 표시할 항목이 없습니다.'));
    return;
  }

  for (const entry of entries) {
    const section = el('div', 'diagnostics-entry');
    const head = el('div', 'diagnostics-entry-head');
    head.appendChild(el('span', 'mono small', entry.name || ''));
    head.appendChild(el('span', 'muted small',
      diagnosticsSizeText(entry.sizeBytes) + (entry.truncated ? ' · 일부' : '')));
    section.appendChild(head);
    if (entry.text !== null && entry.text !== undefined) {
      const pre = el('pre', 'diagnostics-text');
      pre.textContent = entry.text;
      section.appendChild(pre);
    }
    if (entry.note) section.appendChild(el('div', 'muted small', entry.note));
    host.appendChild(section);
  }
}

function windowsPauseActive(record) {
  const until = record?.telemetry?.windowsUpdatePausedUntil;
  if (!until) return false;
  const time = new Date(until).getTime();
  return Number.isFinite(time) && time > Date.now();
}

function windowsMaxPauseDays(record) {
  const max = Number(record?.telemetry?.windowsUpdateMaxPauseDays);
  return Number.isFinite(max) && max > 0 ? max : 35;
}

async function pauseWindowsUpdate(record) {
  const agent = record.agent;
  const maxDays = windowsMaxPauseDays(record);
  if (!confirm(
    `${agent.machineName} PC의 Windows 업데이트를 일시중지할까요?\n\n` +
    `· 이 PC의 숨은 최대 기간인 ${maxDays}일까지 설정합니다.\n` +
    '· Windows 설정의 "업데이트 일시중지"와 같은 장치 설정을 바꿉니다.\n' +
    '· 진행 중인 UpdateAgent 작업 일시중지와는 별개입니다.')) return;
  await api(`/api/admin/agents/${encodeURIComponent(agent.agentId)}/windows-update/pause`, {
    method: 'POST',
    body: JSON.stringify({ days: 0 }),
  });
  toast(`${agent.machineName}: Windows 업데이트 일시중지 명령을 보냈습니다.`, 'success');
  await refresh();
}

async function resumeWindowsUpdate(record) {
  const agent = record.agent;
  if (!confirm(`${agent.machineName} PC의 Windows 업데이트 일시중지를 해제할까요?`)) return;
  await api(`/api/admin/agents/${encodeURIComponent(agent.agentId)}/windows-update/resume`, {
    method: 'POST',
  });
  toast(`${agent.machineName}: Windows 업데이트 재개 명령을 보냈습니다.`, 'success');
  await refresh();
}

// ---------------- Windows 자동 로그온 ----------------

function autoLogonStatusHtml(info) {
  if (!info) return '<span class="muted">에이전트 상태 없음</span>';
  const parts = [];
  if (info.configured) {
    parts.push(`<span class="strong">${escapeHtml(`${info.domain || ''}\\${info.userName || ''}`)}</span> 설정됨`);
  } else if (info.enabled || info.hasStoredCredential) {
    parts.push('일부 설정만 남아 있음 · 계정과 암호를 다시 전송하세요');
  } else {
    parts.push('설정되지 않음');
  }
  if (info.plaintextPasswordPresent) {
    parts.push(chip('평문 DefaultPassword 남음', 'red'));
  }
  return parts.join(' · ');
}

function readAutoLogonSkipPreference() {
  try {
    return localStorage.getItem(AUTO_LOGON_SKIP_KEY) !== 'false';
  } catch {
    return true;
  }
}

function saveAutoLogonSkipPreference(value) {
  try {
    localStorage.setItem(AUTO_LOGON_SKIP_KEY, value ? 'true' : 'false');
  } catch {
    // 저장이 막힌 브라우저에서는 현재 화면의 선택만 적용한다.
  }
}

function autoLogonAccountMatches(info, userName, domain, machineName) {
  if (info?.configured !== true) return false;
  const rawUser = String(userName || '').trim();
  if (!rawUser || rawUser.includes('@')) return false;

  const separator = rawUser.indexOf('\\');
  const embeddedDomain = separator >= 0 ? rawUser.slice(0, separator).trim() : '';
  const user = (separator >= 0 ? rawUser.slice(separator + 1) : rawUser).trim();
  if (!user || user.includes('\\')) return false;

  let desiredDomain = String(domain || '').trim();
  if (!desiredDomain || desiredDomain === '.') {
    desiredDomain = String(machineName || '').trim();
  }
  if (!desiredDomain) return false;
  if (embeddedDomain && embeddedDomain !== '.' &&
      embeddedDomain.toLowerCase() !== desiredDomain.toLowerCase()) return false;

  return String(info.userName || '').trim().toLowerCase() === user.toLowerCase() &&
    String(info.domain || '').trim().toLowerCase() === desiredDomain.toLowerCase();
}

function updateAutoLogonSkipUi() {
  const checkbox = $('#autologon-skip-if-configured');
  const hint = $('#autologon-skip-hint');
  const label = $('#autologon-password-label');
  if (!checkbox) return;

  const configured = autoLogonStatus?.configured === true;
  checkbox.disabled = !configured;
  if (!configured) {
    if (hint) hint.textContent = '아직 Windows 자동 로그온이 설정되지 않아 Windows 암호가 필요합니다.';
    if (label) label.textContent = 'Windows 암호';
  } else if (checkbox.checked) {
    if (hint) {
      hint.textContent =
        '마지막 체크인 기준으로 이미 설정되어 있습니다. 계정이 같으면 암호 없이 유지할 수 있습니다.';
    }
    if (label) label.textContent = 'Windows 암호 (변경할 때만 입력)';
  } else {
    if (hint) hint.textContent = '옵션이 꺼져 있어 계정을 유지하려면 Windows 암호를 다시 입력해야 합니다.';
    if (label) label.textContent = 'Windows 암호';
  }
}

function openAutoLogonDialog(record) {
  const agent = record.agent;
  const info = record.telemetry?.autoLogon;
  autoLogonTargetId = agent.agentId;
  autoLogonStatus = info || null;
  autoLogonMachineName = agent.machineName || '';
  const skip = $('#autologon-skip-if-configured');
  if (skip) skip.checked = readAutoLogonSkipPreference();
  $('#autologon-pc').textContent = agent.machineName || agent.agentId;
  $('#autologon-status').innerHTML = autoLogonStatusHtml(info);
  $('#autologon-hint').textContent = info?.configured
    ? '이미 설정된 계정을 그대로 유지하거나 새 계정으로 바꿀 수 있습니다. 로컬 계정만 지원합니다.'
    : '로컬 계정의 사용자 이름과 암호를 입력하세요. 도메인을 비우면 이 PC 이름을 사용합니다.';
  $('#autologon-user').value = info?.userName || '';
  $('#autologon-domain').value = info?.domain || '';
  $('#autologon-password').value = '';
  updateAutoLogonSkipUi();
  $('#autologon-modal').classList.remove('hidden');
  $('#autologon-user').focus();
}

async function submitAutoLogon() {
  if (!autoLogonTargetId) return;
  const userName = $('#autologon-user').value.trim();
  const domain = $('#autologon-domain').value.trim();
  const password = $('#autologon-password').value;
  const skipIfConfigured = $('#autologon-skip-if-configured')?.checked === true;
  const configured = autoLogonStatus?.configured === true;
  const sameAccount = autoLogonAccountMatches(
    autoLogonStatus, userName, domain, autoLogonMachineName);

  if (!userName) {
    toast('Windows 사용자 이름을 입력하세요.', 'error');
    return;
  }
  if (!password) {
    if (!skipIfConfigured) {
      toast('Windows 계정 암호를 입력하세요.', 'error');
      return;
    }
    if (!configured) {
      toast('이 PC는 아직 Windows 자동 로그온이 설정되지 않아 암호가 필요합니다.', 'error');
      return;
    }
    if (!sameAccount) {
      toast('이미 설정된 계정과 다릅니다. 계정을 바꾸려면 Windows 암호를 입력하세요.', 'error');
      return;
    }
  }

  const keeping = !password && configured && sameAccount;
  if (!confirm(
    keeping
      ? `${$('#autologon-pc').textContent} PC의 Windows 자동 로그온을 그대로 유지할까요?\n\n` +
        '· 이미 설정된 계정과 같아 암호를 요구하지 않습니다.\n' +
        '· 새 명령을 보내지 않고 현재 구성을 유지합니다.'
      : `${$('#autologon-pc').textContent} PC를 다음 Windows 부팅부터 자동 로그온되게 설정할까요?\n\n` +
        '· 암호는 학생 PC로 한 번만 전달되며 이 서버 DB에는 평문으로 저장되지 않습니다.\n' +
        '· Windows 계정 암호가 맞는지 확인하세요. 틀리면 다음 부팅 로그온이 실패합니다.\n' +
        '· 업데이트 작업이 끝나면 자동으로 해제됩니다.')) return;

  const button = $('#autologon-save');
  button.disabled = true;
  try {
    const result = await api(
      `/api/admin/agents/${encodeURIComponent(autoLogonTargetId)}/auto-logon/configure`, {
        method: 'POST',
        body: JSON.stringify({ userName, domain, password, skipIfConfigured }),
      });
    $('#autologon-password').value = '';
    $('#autologon-modal').classList.add('hidden');
    toast(
      result?.skipped
        ? (result.message || '이미 Windows 자동 로그온이 설정되어 있어 암호를 요구하지 않았습니다.')
        : 'Windows 자동 로그온 설정 명령을 보냈습니다. 에이전트 체크인 후 적용됩니다.',
      'success');
    await refresh();
  } finally {
    $('#autologon-password').value = '';
    button.disabled = false;
  }
}

async function clearAutoLogon() {
  if (!autoLogonTargetId) return;
  if (!confirm(
    `${$('#autologon-pc').textContent} PC의 Windows 자동 로그온을 해제할까요?\n\n` +
    '· Winlogon 자동 로그온 설정, LSA 비밀, 저장된 자격 증명을 모두 삭제합니다.\n' +
    '· 다음 부팅부터 자동 로그온되지 않습니다.')) return;

  const button = $('#autologon-clear');
  button.disabled = true;
  try {
    await api(`/api/admin/agents/${encodeURIComponent(autoLogonTargetId)}/auto-logon/clear`, {
      method: 'POST',
    });
    $('#autologon-password').value = '';
    $('#autologon-modal').classList.add('hidden');
    toast('Windows 자동 로그온 해제 명령을 보냈습니다. 에이전트 체크인 후 적용됩니다.', 'success');
    await refresh();
  } finally {
    $('#autologon-password').value = '';
    button.disabled = false;
  }
}

async function rebootAgent(agent) {
  if (!confirm(`${agent.machineName} PC를 60초 후 재부팅할까요?\n저장하지 않은 학생 작업이 사라질 수 있습니다.`)) return;
  await api(`/api/admin/agents/${encodeURIComponent(agent.agentId)}/reboot`, {
    method: 'POST',
    body: JSON.stringify({ delaySeconds: 60, reason: '교사 요청에 의한 재부팅' }),
  });
  toast(`${agent.machineName}: 재부팅 명령을 보냈습니다.`, 'success');
}

async function shutdownAgent(agent) {
  if (!confirm(`${agent.machineName} PC를 60초 후 종료할까요?`)) return;
  await api(`/api/admin/agents/${encodeURIComponent(agent.agentId)}/shutdown`, {
    method: 'POST',
    body: JSON.stringify({ delaySeconds: 60, reason: '교사 요청에 의한 종료' }),
  });
  toast(`${agent.machineName}: 종료 명령을 보냈습니다.`, 'success');
}

// ---------------- 서버 전체 일괄 원격 명령 ----------------

async function bulkAgentCommand(label, suffix, payload = null, confirmText = null) {
  const ids = bulkTargetIds();
  if (ids.length === 0) {
    toast('먼저 대상 PC를 선택하거나 적용 대상을 바꾸세요.', 'error');
    return;
  }
  if (confirmText && !confirm(confirmText)) return;

  setBulkBusy(true);
  let succeeded = 0;
  const failures = [];
  try {
    for (const agentId of ids) {
      try {
        const options = { method: 'POST' };
        if (payload) options.body = JSON.stringify(payload);
        await api(`/api/admin/agents/${encodeURIComponent(agentId)}/${suffix}`, options);
        succeeded++;
      } catch (error) {
        failures.push(error.message || '실패');
      }
    }
  } finally {
    setBulkBusy(false);
  }

  if (succeeded > 0) {
    toast(`${label}: ${succeeded}대에 적용했습니다.` +
      (failures.length ? ` (${summarizeFailures(failures)})` : ''), 'success');
  } else {
    toast(`${label} 실패: ${summarizeFailures(failures) || '적용에 실패했습니다.'}`, 'error');
  }
  await refresh();
}

// 같은 실패 사유를 묶어 "3대: 오프라인, 1대: 지원하지 않음"처럼 요약한다.
function summarizeFailures(failures) {
  const groups = new Map();
  for (const message of failures) {
    const key = (message || '실패').trim();
    groups.set(key, (groups.get(key) || 0) + 1);
  }
  return [...groups.entries()]
    .sort((a, b) => b[1] - a[1])
    .slice(0, 2)
    .map(([message, count]) => `${count}대: ${message}`)
    .join(', ');
}

async function bulkWake() {
  await bulkAgentCommand('WoL 깨우기', 'wake');
}

async function bulkRefreshInventory() {
  await bulkAgentCommand('정보 새로고침', 'commands', { type: 'refreshInventory' });
}

async function bulkScanInstalled() {
  await bulkAgentCommand('설치 내역 확인 요청', 'installed-updates/scan');
}

async function bulkWindowsPause() {
  const summary = bulkTargetSummary();
  await bulkAgentCommand(
    'Windows 업데이트 일시중지',
    'windows-update/pause',
    { days: 0 },
    `${bulkScopeLabel()} ${summary.total}대(온라인 ${summary.online}대)의 Windows 업데이트를 ` +
    '각 PC의 숨은 최대 일수까지 일시중지할까요?\n' +
    'Windows 설정의 일시중지와 같은 장치 설정을 바꿉니다.');
}

async function bulkWindowsResume() {
  const summary = bulkTargetSummary();
  await bulkAgentCommand(
    'Windows 업데이트 재개',
    'windows-update/resume',
    null,
    `${bulkScopeLabel()} ${summary.total}대(온라인 ${summary.online}대)의 ` +
    'Windows 업데이트 일시중지를 해제할까요?');
}

function bulkStart() {
  const summary = bulkTargetSummary();
  if (summary.total === 0) {
    toast('먼저 대상 PC를 선택하거나 적용 대상을 바꾸세요.', 'error');
    return;
  }
  openStartDialog(summary.records.map((record) => record.agent.agentId));
}

async function bulkAgentUpdate() {
  const ids = bulkTargetIds();
  if (ids.length === 0) {
    toast('먼저 대상 PC를 선택하거나 적용 대상을 바꾸세요.', 'error');
    return;
  }
  await updateAgents(ids);
}

async function bulkAutoLogonClear() {
  const summary = bulkTargetSummary();
  await bulkAgentCommand(
    '자동 로그온 해제',
    'auto-logon/clear',
    null,
    `${bulkScopeLabel()} ${summary.total}대의 Windows 자동 로그온을 해제할까요?\n` +
    '저장된 자동 로그온 암호도 함께 제거됩니다.');
}

async function bulkUnlock() {
  await bulkAgentCommand('잠금 해제', 'unlock');
}

async function bulkRestartService() {
  const summary = bulkTargetSummary();
  await bulkAgentCommand(
    '서비스 재시작',
    'restart-service',
    null,
    `${bulkScopeLabel()} ${summary.total}대(온라인 ${summary.online}대)의 에이전트 서비스를 재시작할까요?\n` +
    '재시작 중 잠시 체크인이 끊길 수 있습니다.');
}

async function bulkCollectDiagnostics() {
  await collectDiagnostics(bulkTargetIds());
}

async function bulkReboot() {
  const summary = bulkTargetSummary();
  await bulkAgentCommand('재부팅', 'reboot',
    { delaySeconds: 60, reason: '교사 요청에 의한 재부팅' },
    `${bulkScopeLabel()} ${summary.total}대(온라인 ${summary.online}대)를 60초 후 재부팅할까요?\n` +
    '저장하지 않은 학생 작업이 사라질 수 있습니다.');
}

async function bulkShutdown() {
  const summary = bulkTargetSummary();
  await bulkAgentCommand('종료', 'shutdown',
    { delaySeconds: 60, reason: '교사 요청에 의한 종료' },
    `${bulkScopeLabel()} ${summary.total}대(온라인 ${summary.online}대)를 60초 후 종료할까요?`);
}

async function bulkJobCommand(action, label, confirmText) {
  const jobs = activeBulkJobRecords(action);
  if (jobs.length === 0) {
    toast('대상 범위에 진행 중인 작업이 없습니다.', 'error');
    return;
  }
  if (confirmText && !confirm(confirmText(jobs.length))) return;

  setBulkBusy(true);
  let succeeded = 0;
  const failures = [];
  try {
    for (const job of jobs) {
      try {
        await api(`/api/admin/jobs/${encodeURIComponent(job.jobId)}/${action}`, { method: 'POST' });
        succeeded++;
      } catch (error) {
        failures.push(error.message || '실패');
      }
    }
  } finally {
    setBulkBusy(false);
  }

  if (succeeded > 0) {
    toast(`${label}: ${succeeded}개 작업에 적용했습니다.` +
      (failures.length ? ` (${failures.length}개 실패: ${failures[0]})` : ''), 'success');
  } else {
    toast(`${label} 실패: ${failures[0] || '적용할 작업이 없습니다.'}`, 'error');
  }
  await refresh();
}

async function bulkJobPause() {
  await bulkJobCommand('pause', '작업 일시중지', (count) =>
    `${bulkScopeLabel()} 대상 진행 중 작업 ${count}개를 일시중지할까요?\n` +
    'OS별 최대 일시중지 기간이 지나면 자동으로 재개됩니다.');
}

async function bulkJobResume() {
  await bulkJobCommand('resume', '작업 재개', (count) =>
    `${bulkScopeLabel()} 대상 일시중지 작업 ${count}개를 재개할까요?`);
}

async function bulkJobCancel() {
  await bulkJobCommand('cancel', '작업 취소', (count) =>
    `${bulkScopeLabel()} 대상 진행 중 작업 ${count}개를 취소할까요?\n` +
    '진행 중인 설치는 안전한 지점에서 중단됩니다.');
}

async function bulkJobForceStop() {
  await bulkJobCommand('force-stop', '작업 강제 중단', (count) =>
    `${bulkScopeLabel()} 대상 진행 중 작업 ${count}개를 강제 중단할까요?\n\n` +
    '· 예약된 재부팅이 취소되고 남은 업데이트는 설치되지 않습니다.\n' +
    '· 학생 PC의 입력 잠금 오버레이가 즉시 해제됩니다.\n' +
    '· 이미 설치를 시작한 항목은 안전한 지점까지 완료될 수 있습니다.');
}

async function jobCommand(job, action) {
  const target = job.agentName || job.jobId;
  if (action === 'force-stop') {
    const ok = confirm(
      `[강제 중단] ${target} 작업을 지금 중단할까요?\n\n` +
      '· 예약된 재부팅이 취소되고 남은 업데이트는 설치되지 않습니다.\n' +
      '· 학생 PC의 입력 잠금 오버레이가 즉시 해제됩니다.\n' +
      '· 이미 설치를 시작한 항목은 안전한 지점까지 완료될 수 있습니다.\n' +
      '  작업 상태는 체크인에서 취소됨으로 표시됩니다.'
    );
    if (!ok) return;
  } else if (action === 'pause') {
    if (!confirm(`${target} 작업을 일시중지할까요?\nOS별 최대 일시중지 기간이 지나면 자동으로 재개됩니다.`)) return;
  } else {
    const label = action === 'resume' ? '재개' : '취소';
    if (!confirm(`${target} 작업을 ${label}할까요?`)) return;
  }
  await api(`/api/admin/jobs/${encodeURIComponent(job.jobId)}/${action}`, { method: 'POST' });
  toast(action === 'force-stop' ? '강제 중단 명령을 보냈습니다.' : `${jobActionLabel(action)} 명령을 보냈습니다.`, 'success');
  await refresh();
}

function jobActionLabel(action) {
  return action === 'pause' ? '일시중지' : action === 'resume' ? '재개' : '취소';
}

// ---------------- 설치된 업데이트 ----------------

const wait = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

function installedSupports(agent, type) {
  return Array.isArray(agent?.supportedCommandTypes) && agent.supportedCommandTypes.includes(type);
}

function installedKey(item) {
  return `${item.updateId || ''}|${item.revisionNumber || ''}`;
}

function installedRecord() {
  if (!installedAgent) return null;
  return agents.find((record) => record.agent?.agentId === installedAgent.agentId) || null;
}

async function openInstalledUpdates(agent) {
  installedPollToken++;
  installedAgent = agent;
  installedSelected = new Set();
  installedSnapshot = null;
  setInstalledStatus('');
  $('#installed-modal').classList.remove('hidden');
  $('#installed-title').textContent = `설치된 업데이트 · ${agent.machineName || ''}`;
  await reloadInstalledUpdates();
}

function closeInstalledUpdates() {
  installedPollToken++;
  $('#installed-modal')?.classList.add('hidden');
}

function setInstalledStatus(text) {
  const host = $('#installed-status');
  if (host) host.textContent = text || '';
}

async function reloadInstalledUpdates() {
  if (!installedAgent) return;
  try {
    installedSnapshot = await api(`/api/admin/agents/${encodeURIComponent(installedAgent.agentId)}/installed-updates`);
    renderInstalledUpdates();
  } catch (error) {
    toast(error.message || '설치 목록을 불러오지 못했습니다.', 'error');
  }
}

function renderInstalledUpdates() {
  const record = installedRecord();
  const online = record?.online === true;
  const agent = record?.agent || installedAgent || {};
  const snapshot = installedSnapshot || {};
  const items = snapshot.items || [];
  const removable = items.filter((item) => item.isRemovable === true);

  $('#installed-pc').textContent = `${agent.machineName || ''} · ${online ? '온라인' : '오프라인'}`;
  $('#installed-scanned').textContent = snapshot.scannedAt
    ? `${timeText(snapshot.scannedAt)} · ${agoText(snapshot.scannedAt)}`
    : '아직 확인하지 않음';
  const total = Number.isFinite(snapshot.totalCount) ? snapshot.totalCount : items.length;
  const removableCount = Number.isFinite(snapshot.removableCount) ? snapshot.removableCount : removable.length;
  const blockedCount = Number.isFinite(snapshot.nonRemovableCount)
    ? snapshot.nonRemovableCount : Math.max(0, total - removableCount);
  $('#installed-counts').textContent = `전체 ${total}건 · 제거 가능 ${removableCount}건 · 제거 불가 ${blockedCount}건`;

  const list = $('#installed-list');
  list.innerHTML = '';
  if (!snapshot.scannedAt) {
    list.innerHTML = '<div class="empty">아직 확인한 설치 목록이 없습니다. "에이전트에 확인 요청"을 누르세요.</div>';
  } else if (items.length === 0) {
    list.innerHTML = '<div class="empty">설치된 업데이트가 없습니다.</div>';
  } else {
    for (const item of items) {
      const isRemovable = item.isRemovable === true;
      const key = installedKey(item);
      const row = el('div', 'item-row installed-row');
      const check = document.createElement('input');
      check.type = 'checkbox';
      check.disabled = !isRemovable;
      check.checked = isRemovable && installedSelected.has(key);
      check.addEventListener('change', () => {
        if (check.checked) installedSelected.add(key);
        else installedSelected.delete(key);
        renderInstalledUpdates();
      });
      row.appendChild(check);

      const kb = el('div', 'installed-kb', item.kbLabel || 'KB-');
      row.appendChild(kb);

      const title = el('div', 'installed-title');
      const dateText = item.installedAt ? ` · 설치 ${timeText(item.installedAt)}` : '';
      const categoryText = item.categoryName || item.category || '';
      title.innerHTML = `<div>${escapeHtml(valueText(item.title))}</div>` +
        `<div class="muted small">${escapeHtml(valueText(categoryText))}${escapeHtml(dateText)}</div>`;
      row.appendChild(title);

      const state = el('div');
      state.innerHTML = isRemovable ? chip('제거 가능', 'green') : chip('제거 불가', 'gray');
      row.appendChild(state);

      if (!isRemovable && item.removalBlockedReason) {
        row.appendChild(el('div', 'installed-blocked small', item.removalBlockedReason));
      }
      list.appendChild(row);
    }
  }

  const selectAll = $('#installed-select-all');
  selectAll.disabled = removable.length === 0;
  selectAll.checked = removable.length > 0 && removable.every((item) => installedSelected.has(installedKey(item)));
  $('#installed-selected-count').textContent = installedSelected.size > 0 ? `${installedSelected.size}건 선택됨` : '';

  const scanButton = $('#installed-scan');
  scanButton.disabled = !online || !installedSupports(agent, 'listInstalledUpdates');
  scanButton.title = !installedSupports(agent, 'listInstalledUpdates')
    ? '이 에이전트는 설치 목록 확인을 지원하지 않습니다.'
    : online ? '' : '오프라인 PC에는 확인할 수 없습니다.';
  const removeButton = $('#installed-remove');
  removeButton.disabled = installedSelected.size === 0 || !installedSupports(agent, 'removeInstalledUpdates');
  removeButton.title = installedSupports(agent, 'removeInstalledUpdates')
    ? '' : '이 에이전트는 설치 업데이트 제거를 지원하지 않습니다.';
}

async function waitForInstalledSnapshot(token, previousScannedAt, attempts, intervalMs) {
  for (let i = 0; i < attempts; i++) {
    await wait(intervalMs);
    if (installedPollToken !== token || $('#installed-modal')?.classList.contains('hidden')) return null;
    try {
      const snapshot = await api(`/api/admin/agents/${encodeURIComponent(installedAgent.agentId)}/installed-updates`);
      if (snapshot?.scannedAt && snapshot.scannedAt !== previousScannedAt) return snapshot;
    } catch {
      // 확인 중 일시 오류는 다음 재시도에서 다시 읽는다.
    }
  }
  return null;
}

async function requestInstalledScan() {
  if (!installedAgent) return;
  const token = ++installedPollToken;
  const previousScannedAt = installedSnapshot?.scannedAt || null;
  try {
    await api(`/api/admin/agents/${encodeURIComponent(installedAgent.agentId)}/installed-updates/scan`, { method: 'POST' });
  } catch (error) {
    toast(error.message || '확인 요청에 실패했습니다.', 'error');
    return;
  }
  setInstalledStatus('에이전트에서 설치 목록을 확인하고 있습니다...');
  const snapshot = await waitForInstalledSnapshot(token, previousScannedAt, 20, 3000);
  if (installedPollToken !== token) return;
  if (snapshot) {
    installedSnapshot = snapshot;
    installedSelected = new Set();
    setInstalledStatus('');
    renderInstalledUpdates();
    toast('설치 목록을 확인했습니다.');
  } else {
    setInstalledStatus('아직 확인 결과가 없습니다. 잠시 뒤 "목록 새로고침"을 눌러주세요.');
    renderInstalledUpdates();
  }
}

async function removeSelectedInstalled() {
  if (!installedAgent || !installedSnapshot) return;
  const selectedItems = (installedSnapshot.items || [])
    .filter((item) => item.isRemovable === true && installedSelected.has(installedKey(item)));
  if (selectedItems.length === 0) return;
  const labels = selectedItems.map((item) => item.kbLabel || 'KB-').join(', ');
  if (!confirm(`선택한 ${selectedItems.length}건을 제거합니다.\n${labels}\n\n제거한 업데이트는 다시 설치해야 복구됩니다. 계속할까요?`)) return;

  const token = ++installedPollToken;
  const previousScannedAt = installedSnapshot.scannedAt || null;
  try {
    await api(`/api/admin/agents/${encodeURIComponent(installedAgent.agentId)}/installed-updates/remove`, {
      method: 'POST',
      body: JSON.stringify({
        items: selectedItems.map((item) => ({
          updateId: item.updateId,
          revisionNumber: item.revisionNumber || '',
          kbArticleIds: item.kbArticleIds || [],
        })),
      }),
    });
  } catch (error) {
    toast(error.message || '제거 요청에 실패했습니다.', 'error');
    return;
  }

  installedSelected = new Set();
  setInstalledStatus('에이전트에서 선택한 업데이트를 제거하고 있습니다...');
  renderInstalledUpdates();
  const snapshot = await waitForInstalledSnapshot(token, previousScannedAt, 60, 5000);
  if (installedPollToken !== token) return;
  if (snapshot) {
    installedSnapshot = snapshot;
    setInstalledStatus('');
    renderInstalledUpdates();
    toast('제거 후 설치 목록을 확인했습니다.');
  } else {
    setInstalledStatus('제거 결과를 아직 확인하지 못했습니다. 잠시 뒤 "목록 새로고침"을 눌러주세요.');
    renderInstalledUpdates();
  }
  refresh();
}

async function submitStart() {
  // 저장된 PC별 옵션을 쓰면 정책을 보내지 않는다(null). 서버가 개별 > 기본 순으로 해석한다.
  const useSaved = !!$('#p-use-saved-policy')?.checked;
  let policy = useSaved ? null : readPolicyForm('p-');

  // 시작 모달에는 단계적 롤아웃/유지보수 창 입력이 없다. 요청 정책을 보낼 때 서버 기본 정책의
  // 해당 값을 병합하지 않으면 0/null로 덮어써져 PUT /api/admin/policy 설정이 무시된다.
  if (policy) {
    try {
      const effective = await api('/api/admin/policy');
      const defaults = effective?.policy;
      if (defaults) {
        policy = {
          ...policy,
          rolloutBatchSize: defaults.rolloutBatchSize ?? 0,
          rolloutIntervalSeconds: defaults.rolloutIntervalSeconds ?? 0,
          maintenanceWindowStart: defaults.maintenanceWindowStart ?? null,
          maintenanceWindowEnd: defaults.maintenanceWindowEnd ?? null,
          maxPauseHours: defaults.maxPauseHours ?? 0,
        };
      }
    } catch (error) {
      toast(`기본 정책을 불러오지 못했습니다: ${error.message}`, 'error');
      return;
    }
  }

  // 저장 정책을 쓰지 않는 경우 업데이트 범위가 비어 있으면 시작하지 않는다.
  if (policy && !policy.includeSecurity && !policy.includeCritical && !policy.includeImportant &&
      !policy.includeOptional && !policy.includeDrivers && !policy.includeDefinitionUpdates &&
      !policy.includeFeatureUpdates && !policy.getLatestUpdatesImmediately) {
    toast('업데이트 범위를 하나 이상 선택하세요.', 'error');
    return;
  }

  const agentIds = startTargetIds.length > 0 ? [...startTargetIds] : [...selected];
  if (agentIds.length === 0) {
    toast('대상 PC를 선택하세요.', 'error');
    return;
  }

  if (!$('#p-maestro-confirm').checked) {
    toast('Maestro 복원 보호 해제 확인이 필요합니다.', 'error');
    return;
  }

  const note = $('#p-note').value.trim();
  const scheduledRaw = $('#p-scheduled-start')?.value?.trim() || '';
  let scheduledStartAt = null;
  if (scheduledRaw) {
    const scheduled = new Date(scheduledRaw);
    if (Number.isNaN(scheduled.getTime())) {
      toast('예약 시작 시각이 올바르지 않습니다.', 'error');
      return;
    }
    if (scheduled.getTime() <= Date.now()) {
      toast('예약 시작 시각은 현재 시각보다 미래여야 합니다.', 'error');
      return;
    }
    scheduledStartAt = scheduled.toISOString();
  }

  const button = $('#start-submit');
  button.disabled = true;
  try {
    const result = await api('/api/admin/jobs/start', {
      method: 'POST',
      body: JSON.stringify({
        agentIds,
        policy,
        saveAsAgentPolicy: !useSaved && $('#p-save-policy').checked,
        maestroConfirmed: true,
        confirmedBy: 'teacher',
        note,
        scheduledStartAt,
      }),
    });

    if (result.warnings && result.warnings.length > 0) {
      toast(result.warnings.join(' / '), 'error');
    }
    if (result.errors && result.errors.length > 0) {
      toast(result.errors.join(' / '), 'error');
    }
    if (result.jobIds && result.jobIds.length > 0) {
      const scheduledLabel = result.scheduledStartAt
        ? new Date(result.scheduledStartAt).toLocaleString('ko-KR', {
          month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit',
        })
        : '';
      toast(scheduledLabel
        ? `${result.jobIds.length}대 작업을 ${scheduledLabel} 예약 시작으로 등록했습니다.`
        : `${result.jobIds.length}대에 작업을 배정했습니다.`, 'success');
      $('#start-modal').classList.add('hidden');
      for (const id of agentIds) selected.delete(id);
      startTargetIds = [];
      await refresh();
    }
  } catch (error) {
    toast(error.message, 'error');
  } finally {
    button.disabled = false;
  }
}

function updateSavedPolicyUi() {
  const useSaved = $('#p-use-saved-policy');
  const save = $('#p-save-policy');
  const hint = $('#p-saved-policy-hint');
  if (save) save.disabled = !!useSaved?.checked;
  if (!hint) return;

  const { withOverride, total } = savedPolicySelection;
  if (useSaved?.checked) {
    hint.textContent = withOverride > 0
      ? `저장된 옵션 사용: 선택한 ${total}대 중 ${withOverride}대에 저장된 값을 적용합니다.`
      : `저장된 옵션 사용: 저장된 값이 없어 선택한 ${total}대에 서버 기본 정책을 적용합니다.`;
  } else if (total > 0) {
    hint.textContent = withOverride > 0
      ? `선택한 ${total}대 중 ${withOverride}대에 저장된 옵션이 있습니다.`
      : '선택한 PC에 저장된 개별 옵션이 없습니다.';
  } else {
    hint.textContent = '';
  }
}

function openStartDialog(agentIds) {
  const requested = agentIds && agentIds.length > 0 ? agentIds : [...selected];
  const requestedSet = new Set(requested);
  const records = agents.filter((a) => requestedSet.has(a.agent.agentId));
  if (requested.length === 0) {
    toast('먼저 대상 PC를 선택하거나 적용 대상을 바꾸세요.', 'error');
    return;
  }
  if (records.length === 0) {
    toast('대상 PC 정보를 찾을 수 없습니다.', 'error');
    return;
  }
  startTargetIds = records.map((a) => a.agent.agentId);

  // 감지 실패도 Maestro가 있을 수 있으므로 확인 절차를 건너뛰지 않는다.
  const anyMaestro = records.some((a) =>
    a.agent.maestroInstalled || a.agent.maestroDetectionFailed ||
    a.telemetry?.maestro?.detectionFailed === true);
  $('#maestro-block').classList.toggle('hidden', !anyMaestro);
  if (anyMaestro) $('#p-maestro-confirm').checked = false;
  else $('#p-maestro-confirm').checked = true;

  startCapability = capabilitiesFor(records);
  renderOsMix('#start-os-mix', startCapability);
  applyPolicyCapabilities('p-', startCapability);
  const allServer = records.length > 0 && [...startCapability.groups.keys()]
    .every((id) => id === 'server' || id === 'server-core');
  setPolicyPreset('p-', allServer ? 'server-safe' : 'standard', startCapability);
  savedPolicySelection = {
    withOverride: records.filter((r) => !!agentPolicies[r.agent.agentId]?.hasOverride).length,
    total: records.length,
  };
  $('#p-use-saved-policy').checked = false;
  $('#p-save-policy').checked = false;
  const scheduledInput = $('#p-scheduled-start');
  if (scheduledInput) scheduledInput.value = '';
  updateSavedPolicyUi();

  $('#start-target-count').textContent = `${records.length}대`;
  $('#start-modal').classList.remove('hidden');
}

async function openAgentPolicyDialog(agent) {
  try {
    const data = await api(`/api/admin/agents/${encodeURIComponent(agent.agentId)}/policy`);
    agentPolicyTargetId = agent.agentId;
    $('#ap-agent-name').textContent = agent.machineName || agent.agentId;
    $('#ap-source').textContent = data.source || '기본 정책';
    agentPolicyCapability = capabilitiesFor([agent]);
    renderOsMix('#ap-os-mix', agentPolicyCapability);
    // 먼저 정책 값을 쓰고, 그 다음 OS 제한으로 비활성화·해제한다(역순이면 꺼진 옵션이 다시 켜질 수 있음).
    writePolicyForm('ap-', data.policy || {});
    applyPolicyCapabilities('ap-', agentPolicyCapability);
    $('#ap-preset').value = 'custom';
    updatePresetHint('ap-', 'custom', agentPolicyCapability);
    $('#agent-policy-modal').classList.remove('hidden');
  } catch (error) {
    toast(error.message, 'error');
  }
}

async function saveAgentPolicy() {
  if (!agentPolicyTargetId) return;
  const button = $('#ap-save');
  button.disabled = true;
  try {
    await api(`/api/admin/agents/${encodeURIComponent(agentPolicyTargetId)}/policy`, {
      method: 'PUT',
      body: JSON.stringify({ policy: readPolicyForm('ap-') }),
    });
    toast('이 PC의 업데이트 옵션을 저장했습니다.', 'success');
    $('#agent-policy-modal').classList.add('hidden');
    await refresh();
  } catch (error) {
    toast(error.message, 'error');
  } finally {
    button.disabled = false;
  }
}

async function resetAgentPolicy() {
  if (!agentPolicyTargetId) return;
  if (!confirm('이 PC의 개별 옵션을 삭제하고 서버 기본 정책으로 되돌릴까요?')) return;
  try {
    await api(`/api/admin/agents/${encodeURIComponent(agentPolicyTargetId)}/policy`, {
      method: 'DELETE',
    });
    toast('기본 정책으로 되돌렸습니다.', 'success');
    $('#agent-policy-modal').classList.add('hidden');
    await refresh();
  } catch (error) {
    toast(error.message, 'error');
  }
}

function renderJobDetail(data) {
  const job = data.summary;
  detailJob = job;
  const detailActions = $('#detail-actions');
  if (detailActions) {
    const active = isActiveJobState(job.state);
    detailActions.classList.toggle('hidden', !active);
    const pauseButton = $('#detail-pause-button');
    if (pauseButton) {
      pauseButton.textContent = String(job.state || '').toLowerCase() === 'paused' ? '재개' : '일시중지';
    }
  }
  const [label, tone] = jobStateInfo(job);
  $('#detail-title').textContent = `${data.machineName || job.agentName || ''} · ${job.jobId}`;

  const dryRun = job.isDryRun === null || job.isDryRun === undefined
    ? chip(UNKNOWN, 'gray') : job.isDryRun ? chip('DRY RUN', 'purple') : '';
  const percentText = job.progressPercent === null || job.progressPercent === undefined
    ? ABSENT : `${job.progressPercent}%`;
  const totalText = valueText(job.totalItems);
  const installedText = valueText(job.installedItems);
  const failedText = valueText(job.failedItems);
  const rolledBackText = Number(job.rolledBackItems) > 0
    ? ` · 롤백 재설치 ${job.rolledBackItems}` : '';
  const autoRetryText = Number(job.autoRetryCount) > 0
    ? ` · 자동 재시도 ${job.autoRetryCount}회` : '';
  const rebootText = job.rebootCount === null || job.rebootCount === undefined ||
    job.maxRebootCount === null || job.maxRebootCount === undefined
    ? ABSENT : `${job.rebootCount}/${job.maxRebootCount}회`;
  const summary = $('#detail-summary');
  summary.innerHTML = `
    <div class="detail-row"><span>상태</span><span>${chip(label, tone)} ${dryRun} ${escapeHtml(valueText(job.phase))}</span></div>
    <div class="detail-row"><span>진행</span><span>${escapeHtml(percentText)}</span></div>
    <div class="progress${isActiveJobState(job.state) && String(job.state || '').toLowerCase() !== 'paused' ? ' working' : ''}"><div style="width:${Math.max(0, Math.min(100, Number(job.progressPercent) || 0))}%"></div></div>
    <div class="detail-row"><span>항목</span><span>전체 ${escapeHtml(totalText)} · 설치 ${escapeHtml(installedText)} · 실패 ${escapeHtml(failedText)}${escapeHtml(rolledBackText)}</span></div>
    <div class="detail-row"><span>재부팅</span><span>${escapeHtml(rebootText)}${escapeHtml(autoRetryText)}</span></div>
    <div class="detail-row"><span>메시지</span><span>${escapeHtml(valueText(job.message))}</span></div>
    <div class="detail-row"><span>시작</span><span>${escapeHtml(timeText(job.startedAt))}</span></div>
    <div class="detail-row"><span>갱신</span><span>${escapeHtml(timeText(job.updatedAt))}</span></div>
    <div class="detail-row"><span>상관관계 ID</span><span>${escapeHtml(valueText(data.correlationId))}</span></div>
    ${job.lastError ? `<div class="alert-inline">${escapeHtml(job.lastError)}</div>` : ''}
  `;

  const items = $('#detail-items');
  items.innerHTML = '';
  const detailItems = (data.detail && data.detail.items) || [];
  if (detailItems.length === 0) {
    items.innerHTML = '<div class="empty">항목 정보가 아직 없습니다.</div>';
  } else {
    for (const item of detailItems) {
      const row = el('div', 'item-row');
      const itemState = String(item.state || '').toLowerCase();
      row.innerHTML = `<div class="item-kb mono">${escapeHtml(item.kbArticleIds || 'KB 번호 없음')}</div>
        <div class="item-title">${escapeHtml(item.title || '')}</div>
        <div class="item-state state-${escapeHtml(itemState)}">${escapeHtml(itemState)}</div>
        ${item.error ? `<div class="item-error">${escapeHtml(item.error)}</div>` : ''}`;
      items.appendChild(row);
    }
  }

  const checks = $('#detail-checks');
  checks.innerHTML = '';
  const preflight = (data.detail && data.detail.preflightChecks) || [];
  if (preflight.length === 0) {
    checks.innerHTML = '<div class="empty">사전 점검 정보가 없습니다.</div>';
  } else {
    for (const check of preflight) {
      const status = String(check.status || '').toLowerCase();
      const row = el('div', `check-row check-${status}`);
      row.innerHTML = `<div class="check-name">${escapeHtml(check.name)}</div>
        <div class="check-msg">${escapeHtml(check.message)}</div>`;
      checks.appendChild(row);
    }
  }

  renderMaestro(data);
  renderTimeline(data);
}

function renderTimeline(data) {
  const host = $('#detail-timeline');
  const timeline = Array.isArray(data.timeline) ? data.timeline : [];
  if (timeline.length === 0) {
    host.innerHTML = `<div class="empty">타임라인 기록이 ${ABSENT}.</div>`;
    return;
  }

  const actorLabels = { teacher: '교사', agent: '에이전트', system: '시스템' };
  host.innerHTML = timeline.map((entry) => {
    const stateText = `${valueText(entry.fromState)} → ${valueText(entry.toState)}`;
    const actorText = valueText(actorLabels[entry.actor] || entry.actor);
    return `<div class="detail-row"><span>${escapeHtml(timeText(entry.timestamp))}</span>`
      + `<span>${escapeHtml(actorText)} · ${escapeHtml(valueText(entry.event))} · ${escapeHtml(stateText)}</span></div>`
      + `<div class="muted small">${escapeHtml(valueText(entry.phase))} ${escapeHtml(valueText(entry.message))}</div>`;
  }).join('');
}

function renderMaestro(data) {
  const host = $('#detail-maestro');
  const checklist = data.maestro;
  if (!checklist) {
    host.innerHTML = '<div class="empty">Maestro 확인 정보가 없습니다.</div>';
    return;
  }

  const verified = checklist.markerStatus === 'markerVerified';
  const failed = checklist.markerStatus === 'verificationFailed';

  host.innerHTML = `
    <div class="detail-row"><span>보호 해제 확인</span><span>${checklist.protectionSuspendedConfirmed ? '완료' : '대기'}</span></div>
    <div class="detail-row"><span>현재 상태 저장</span><span>${checklist.stateSavedConfirmed ? '완료' : '대기'}</span></div>
    <div class="detail-row"><span>보호 재활성화</span><span>${checklist.protectionRestoredConfirmed ? '완료' : '대기'}</span></div>
    <div class="detail-row"><span>복원 마커</span><span>${verified ? '검증됨' : failed ? '검증 실패' : '미검증'}</span></div>
    ${checklist.markerMessage ? `<div class="muted small">${escapeHtml(checklist.markerMessage)}</div>` : ''}
  `;

  if (checklist.markerStatus === 'verificationFailed') {
    host.innerHTML += `<div class="alert-inline">재부팅 후 마커가 사라졌습니다. Maestro 복원이 아직 켜져 있을 가능성이 높습니다. 먼저 보호를 해제한 뒤 다시 작업하세요.</div>`;
  }

  const actions = el('div', 'row gap wrap');
  if (!checklist.protectionSuspendedConfirmed) {
    actions.appendChild(actionButton('보호 해제 확인', async () => {
      await api(`/api/admin/jobs/${encodeURIComponent(data.summary.jobId)}/maestro/protection-suspended`, { method: 'POST' });
      toast('보호 해제 확인을 기록했습니다.', 'success');
      await refreshJobDetail(data.summary.jobId);
    }));
  }

  const job = data.summary;
  if (job.isTerminal) {
    actions.appendChild(actionButton('상태 저장 + 보호 재활성화 확인', async () => {
      await api(`/api/admin/jobs/${encodeURIComponent(job.jobId)}/maestro/restored`, {
        method: 'POST',
        body: JSON.stringify({ stateSaved: true, protectionRestored: true }),
      });
      toast('Maestro 복원 보호 재설정을 기록했습니다.', 'success');
      await refreshJobDetail(job.jobId);
    }));
  }

  host.appendChild(actions);

  if (data.beforeStartMessages && data.beforeStartMessages.length > 0) {
    const list = el('ul', 'guide-list');
    for (const message of data.beforeStartMessages) list.appendChild(el('li', '', message));
    host.appendChild(el('div', 'section-label', '작업 전 확인'));
    host.appendChild(list);
  }

  if (data.afterCompleteMessages && data.afterCompleteMessages.length > 0 && job.isTerminal) {
    const list = el('ul', 'guide-list');
    for (const message of data.afterCompleteMessages) list.appendChild(el('li', '', message));
    host.appendChild(el('div', 'section-label', '작업 후 확인'));
    host.appendChild(list);
  }
}

// ---------------- GitHub 업데이트 확인 ----------------

const UPDATE_CHECK_INTERVAL_MS = 30 * 60 * 1000;
const UPDATE_DISMISS_KEY = 'ua_dismissed_update_version';

let updateInfo = null;
let lastUpdateCheck = 0;
let updateCheckInFlight = false;

function formatBytes(bytes) {
  if (!bytes || bytes <= 0) return '';
  const units = ['B', 'KB', 'MB', 'GB'];
  let value = bytes;
  let index = 0;
  while (value >= 1024 && index < units.length - 1) {
    value /= 1024;
    index += 1;
  }
  return `${value.toFixed(index === 0 ? 0 : 1)} ${units[index]}`;
}

function formatDate(value) {
  if (!value) return '';
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return '';
  return date.toLocaleDateString('ko-KR', { year: 'numeric', month: '2-digit', day: '2-digit' });
}

const REPOSITORY_URL = 'https://github.com/ahbiyout-all/WinAutoUpdate';
const RELEASES_URL = 'https://github.com/ahbiyout-all/WinAutoUpdate/releases';
const SAFE_EXTERNAL_HOSTS = new Set([
  'github.com',
  'www.github.com',
  'api.github.com',
  'objects.githubusercontent.com',
  'githubusercontent.com',
  'raw.githubusercontent.com',
]);

// 서버가 정규화해도 브라우저에서 한 번 더 검사한다. http/https + GitHub 호스트만 허용한다.
function safeExternalUrl(value, fallback) {
  try {
    const parsed = new URL(value || fallback, window.location.href);
    if (parsed.protocol !== 'https:' && parsed.protocol !== 'http:') return fallback;
    if (!SAFE_EXTERNAL_HOSTS.has(parsed.hostname.toLowerCase())) return fallback;
    if (parsed.protocol === 'http:') return fallback;
    return parsed.href;
  } catch {
    return fallback;
  }
}

function setExternalAnchor(anchor, value, fallback) {
  anchor.href = safeExternalUrl(value, fallback);
  anchor.target = '_blank';
  anchor.rel = 'noopener noreferrer';
}

let serverPortLabel = '';

function applyUpdateInfo(info) {
  if (!info) return;

  $('#version-text').textContent = `v${info.currentVersion || '?'}${serverPortLabel ? ` · ${serverPortLabel}` : ''}`;
  $('#version-button').title = info.checkSucceeded
    ? `현재 v${info.currentVersion} · 최신 v${info.latestVersion}`
    : `현재 v${info.currentVersion} · 업데이트 확인 실패`;

  $('#version-dot').classList.toggle('hidden', !info.updateAvailable);

  if (!info.updateAvailable) {
    $('#update-modal').classList.add('hidden');
    return;
  }

  $('#update-current').textContent = `v${info.currentVersion}`;
  $('#update-latest').textContent = `v${info.latestVersion}`;

  const meta = [];
  if (info.releaseName) meta.push(info.releaseName);
  if (info.publishedAt) meta.push(`${formatDate(info.publishedAt)} 배포`);
  if (info.assetName) {
    const size = formatBytes(info.assetSizeBytes);
    meta.push(size ? `${info.assetName} · ${size}` : info.assetName);
  }
  $('#update-meta').textContent = meta.join(' · ');

  setExternalAnchor($('#update-github-link'), info.repositoryUrl, REPOSITORY_URL);
  setExternalAnchor($('#update-release-link'), info.releaseUrl, RELEASES_URL);

  const download = $('#update-download');
  const assetUrl = safeExternalUrl(info.assetUrl, safeExternalUrl(info.releaseUrl, RELEASES_URL));
  setExternalAnchor(download, assetUrl, RELEASES_URL);
  download.textContent = assetUrl === RELEASES_URL ? '릴리스 열기' : '업데이트 내려받기';

  $('#update-notes').textContent = (info.releaseNotes || '').trim();

  if (sessionStorage.getItem(UPDATE_DISMISS_KEY) !== info.latestVersion) {
    $('#update-modal').classList.remove('hidden');
  }
}

async function maybeCheckForUpdates(force) {
  if (updateCheckInFlight) return;

  const now = Date.now();
  if (!force && now - lastUpdateCheck < UPDATE_CHECK_INTERVAL_MS) return;

  updateCheckInFlight = true;
  lastUpdateCheck = now;
  try {
    const info = await api(`/api/admin/update${force ? '?force=true' : ''}`);
    updateInfo = info;
    applyUpdateInfo(info);
  } catch {
    // 네트워크 오류는 refresh()에서 이미 표시한다.
  } finally {
    updateCheckInFlight = false;
  }
}

function dismissUpdate() {
  if (updateInfo?.latestVersion) {
    sessionStorage.setItem(UPDATE_DISMISS_KEY, updateInfo.latestVersion);
  }
  $('#update-modal').classList.add('hidden');
}

function setupUpdateDialog() {
  $('#update-close').addEventListener('click', dismissUpdate);
  $('#update-later').addEventListener('click', dismissUpdate);
  $('#update-download').addEventListener('click', () => {
    // 다운로드를 시작한 뒤 팝업은 닫아 둔다.
    setTimeout(dismissUpdate, 300);
  });
  $('#update-modal').addEventListener('click', (event) => {
    if (event.target === $('#update-modal')) dismissUpdate();
  });

  $('#version-button').addEventListener('click', async () => {
    if (updateInfo?.updateAvailable) {
      $('#update-modal').classList.remove('hidden');
      return;
    }

    await maybeCheckForUpdates(true);

    if (updateInfo?.updateAvailable) {
      $('#update-modal').classList.remove('hidden');
    } else if (updateInfo && !updateInfo.checkSucceeded) {
      toast(`업데이트 확인 실패: ${updateInfo.error || 'GitHub에 연결할 수 없습니다.'}`, 'error');
    } else {
      toast(`최신 버전을 사용 중입니다 (v${updateInfo?.currentVersion || '?'})`, 'success');
    }
  });
}

// ---------------- 초기화 ----------------

function wireEvents() {
  $('#refresh-button').addEventListener('click', () => refresh());
  $('#audit-clear-button').addEventListener('click', clearLogs);
  $('#jobs-clear-button').addEventListener('click', clearJobHistory);
  for (const [, selector] of AUDIT_FILTER_FIELDS) {
    const field = $(selector);
    if (!field) continue;
    field.addEventListener(field.type === 'date' ? 'change' : 'input', scheduleAuditRefresh);
  }
  $('#audit-filter-reset')?.addEventListener('click', () => {
    resetAuditFilters();
    refresh();
  });
  $('#audit-csv-button')?.addEventListener('click', downloadAuditCsv);
  window.addEventListener('popstate', () => {
    applyDashboardFilters(readDashboardFilters(location.search), { writeUrl: false });
  });
  $('#select-all').addEventListener('change', (event) => {
    if (event.target.checked) {
      for (const record of visibleAgents()) selected.add(record.agent.agentId);
    } else {
      for (const record of visibleAgents()) selected.delete(record.agent.agentId);
    }
    renderAgents();
  });
  $('#agent-register-button')?.addEventListener('click', async () => {
    try {
      await openAgentRegisterDialog();
    } catch (error) {
      toast(error.message || '에이전트 등록 관리 창을 열지 못했습니다.', 'error');
    }
  });
  $('#agent-register-close')?.addEventListener('click', () => $('#agent-register-modal')?.classList.add('hidden'));
  $('#agent-register-done')?.addEventListener('click', () => $('#agent-register-modal')?.classList.add('hidden'));
  $('#agent-register-reload')?.addEventListener('click', () => reloadAgentRegisterList());
  $('#agent-register-filter')?.addEventListener('input', renderAgentRegisterList);
  $('#agent-register-modal')?.addEventListener('click', (event) => {
    if (event.target === $('#agent-register-modal')) $('#agent-register-modal')?.classList.add('hidden');
  });
  $('#commands-close')?.addEventListener('click', () => $('#commands-modal')?.classList.add('hidden'));
  $('#commands-reload')?.addEventListener('click', () => reloadCommands());
  $('#commands-status-filter')?.addEventListener('change', () => reloadCommands());
  $('#commands-csv')?.addEventListener('click', downloadCommandsCsv);
  $('#diagnosis-close')?.addEventListener('click', () => $('#diagnosis-modal')?.classList.add('hidden'));
  $('#diagnosis-reload')?.addEventListener('click', () => reloadDiagnosis());
  $('#diagnosis-modal')?.addEventListener('click', (event) => {
    if (event.target === $('#diagnosis-modal')) $('#diagnosis-modal')?.classList.add('hidden');
  });
  $('#detail-diagnosis-button')?.addEventListener('click', () => {
    if (!detailJob || !detailJob.agentId) return;
    openDiagnosis({ agentId: detailJob.agentId, machineName: detailJob.agentName });
  });
  $('#diagnostics-close')?.addEventListener('click', () => $('#diagnostics-modal')?.classList.add('hidden'));
  $('#diagnostics-reload')?.addEventListener('click', () => reloadDiagnosticsList(true));
  $('#diagnostics-download')?.addEventListener('click', () => {
    const fileName = diagnosticsSelectedFile || diagnosticsFiles[0]?.fileName;
    if (fileName) downloadDiagnosticsFile(fileName);
  });
  $('#diagnostics-modal')?.addEventListener('click', (event) => {
    if (event.target === $('#diagnostics-modal')) $('#diagnostics-modal')?.classList.add('hidden');
  });
  $('#bulk-scope').addEventListener('change', (event) => {
    bulkTargetScope = event.target.value;
    updateBulkActions();
  });
  $('#start-button').addEventListener('click', () => bulkStart());
  $('#agent-update-button')?.addEventListener('click', async () => {
    try {
      await bulkAgentUpdate();
    } catch (error) {
      toast(error.message || '에이전트 업데이트 중 오류가 발생했습니다.', 'error');
    }
  });
  const bulkHandlers = [
    ['#bulk-wake', bulkWake, 'WoL 깨우기'],
    ['#bulk-refresh', bulkRefreshInventory, '정보 새로고침'],
    ['#bulk-scan', bulkScanInstalled, '설치 내역 확인 요청'],
    ['#bulk-windows-pause', bulkWindowsPause, 'Windows 업데이트 일시중지'],
    ['#bulk-windows-resume', bulkWindowsResume, 'Windows 업데이트 재개'],
    ['#bulk-start', bulkStart, '업데이트 시작'],
    ['#bulk-agent-update', bulkAgentUpdate, '에이전트 업데이트'],
    ['#bulk-restart-service', bulkRestartService, '서비스 재시작'],
    ['#bulk-diagnostics', bulkCollectDiagnostics, '진단 수집'],
    ['#bulk-autologon-clear', bulkAutoLogonClear, '자동 로그온 해제'],
    ['#bulk-unlock', bulkUnlock, '잠금 해제'],
    ['#bulk-reboot', bulkReboot, '재부팅'],
    ['#bulk-shutdown', bulkShutdown, '종료'],
    ['#bulk-job-pause', bulkJobPause, '작업 일시중지'],
    ['#bulk-job-resume', bulkJobResume, '작업 재개'],
    ['#bulk-job-cancel', bulkJobCancel, '작업 취소'],
    ['#bulk-job-force-stop', bulkJobForceStop, '작업 강제 중단'],
  ];
  for (const [selector, handler, label] of bulkHandlers) {
    $(selector)?.addEventListener('click', async () => {
      try {
        await handler();
      } catch (error) {
        toast(error.message || `${label} 중 오류가 발생했습니다.`, 'error');
      }
    });
  }
  $('#monitor-button').addEventListener('click', async () => {
    try {
      // 앱 모드에서는 window.open이 차단되므로 서버를 거쳐 트레이에 열기를 요청한다.
      await api('/api/admin/monitor/open', { method: 'POST' });
    } catch {
      window.open('/monitor.html', '_blank');
    }
  });
  $('#start-close').addEventListener('click', () => $('#start-modal').classList.add('hidden'));
  $('#start-cancel').addEventListener('click', () => $('#start-modal').classList.add('hidden'));
  $('#start-submit').addEventListener('click', submitStart);
  $('#p-use-saved-policy')?.addEventListener('change', updateSavedPolicyUi);
  $('#ap-close').addEventListener('click', () => $('#agent-policy-modal').classList.add('hidden'));
  $('#ap-cancel').addEventListener('click', () => $('#agent-policy-modal').classList.add('hidden'));
  $('#ap-save').addEventListener('click', saveAgentPolicy);
  $('#ap-reset').addEventListener('click', resetAgentPolicy);
  $('#autologon-close')?.addEventListener('click', () => {
    $('#autologon-password').value = '';
    $('#autologon-modal').classList.add('hidden');
  });
  $('#autologon-cancel')?.addEventListener('click', () => {
    $('#autologon-password').value = '';
    $('#autologon-modal').classList.add('hidden');
  });
  $('#autologon-skip-if-configured')?.addEventListener('change', (event) => {
    saveAutoLogonSkipPreference(event.target.checked);
    updateAutoLogonSkipUi();
  });
  $('#autologon-save')?.addEventListener('click', async () => {
    try { await submitAutoLogon(); }
    catch (error) { toast(error.message || '자동 로그온 설정에 실패했습니다.', 'error'); }
  });
  $('#autologon-clear')?.addEventListener('click', async () => {
    try { await clearAutoLogon(); }
    catch (error) { toast(error.message || '자동 로그온 해제에 실패했습니다.', 'error'); }
  });
  $('#autologon-modal')?.addEventListener('click', (event) => {
    if (event.target === $('#autologon-modal')) {
      $('#autologon-password').value = '';
      $('#autologon-modal').classList.add('hidden');
    }
  });
  $('#detail-close').addEventListener('click', () => {
    $('#detail-modal').classList.add('hidden');
    openJobId = null;
  });
  $('#detail-pause-button')?.addEventListener('click', async () => {
    if (!detailJob) return;
    const action = String(detailJob.state || '').toLowerCase() === 'paused' ? 'resume' : 'pause';
    try { await jobCommand(detailJob, action); }
    catch (error) { toast(error.message || '요청에 실패했습니다.', 'error'); }
  });
  $('#detail-cancel-button')?.addEventListener('click', async () => {
    if (!detailJob) return;
    try { await jobCommand(detailJob, 'cancel'); }
    catch (error) { toast(error.message || '요청에 실패했습니다.', 'error'); }
  });
  $('#detail-force-button')?.addEventListener('click', async () => {
    if (!detailJob) return;
    try { await jobCommand(detailJob, 'force-stop'); }
    catch (error) { toast(error.message || '요청에 실패했습니다.', 'error'); }
  });
  $('#installed-close')?.addEventListener('click', closeInstalledUpdates);
  $('#installed-reload')?.addEventListener('click', async () => {
    installedPollToken++;
    setInstalledStatus('');
    await reloadInstalledUpdates();
  });
  $('#installed-scan')?.addEventListener('click', async () => {
    try { await requestInstalledScan(); }
    catch (error) { toast(error.message || '확인 요청에 실패했습니다.', 'error'); }
  });
  $('#installed-remove')?.addEventListener('click', async () => {
    try { await removeSelectedInstalled(); }
    catch (error) { toast(error.message || '제거 요청에 실패했습니다.', 'error'); }
  });
  $('#installed-select-all')?.addEventListener('change', (event) => {
    const items = installedSnapshot?.items || [];
    installedSelected = new Set(
      event.target.checked
        ? items.filter((item) => item.isRemovable === true).map(installedKey)
        : []);
    renderInstalledUpdates();
  });
  $('#installed-modal')?.addEventListener('click', (event) => {
    if (event.target === $('#installed-modal')) closeInstalledUpdates();
  });
  $('#detail-modal').addEventListener('click', (event) => {
    if (event.target === $('#detail-modal')) {
      $('#detail-modal').classList.add('hidden');
      openJobId = null;
    }
  });
}

wirePolicyForm('p-');
wirePolicyForm('ap-');
wireEvents();
setupUpdateDialog();

// 같은 대역의 다른 교실 서버와 구분할 수 있게 현재 서버의 포트 프리셋을 배지에 표시한다.
async function loadPortLabel() {
  try {
    const info = await api('/api/health');
    serverPortLabel = info?.portPreset || (info?.port ? `포트 ${info.port}` : '');
    if (serverPortLabel) {
      const versionText = $('#version-text');
      if (versionText && versionText.textContent && !versionText.textContent.includes('·')) {
        versionText.textContent = `${versionText.textContent} · ${serverPortLabel}`;
      }
    }
  } catch {
    // 표시 전용 정보이므로 실패해도 대시보드 동작을 막지 않는다.
  }
}
loadPortLabel();
applyDashboardFilters(readDashboardFilters(location.search), { writeUrl: false });
pendingJobId = new URLSearchParams(location.search).get('job');
refresh();
consumeDeepLink();
setInterval(refresh, 5000);
