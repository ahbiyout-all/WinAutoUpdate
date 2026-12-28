// 선택적 관리자 인증 공통 처리.
// 서버가 관리자 토큰을 요구할 때만 로그인 창을 띄우고, 토큰은 현재 탭의
// sessionStorage에만 보관한다(URL·로그·브라우저 영구 저장소 사용 안 함).
(function () {
  const STORAGE_KEY = 'updateagent.admin.token';
  const TOKEN_HEADER = 'X-Admin-Token';
  const AUTH_CHECK_PATH = '/api/admin/auth/check';

  let memoryToken = '';
  let authRequired = false;
  let gateElement = null;
  let gateError = null;
  let gateInput = null;
  let gateButton = null;
  let logoutButton = null;
  let verifying = false;

  function node(tag, className, text) {
    const item = document.createElement(tag);
    if (className) item.className = className;
    if (text !== undefined && text !== null) item.textContent = text;
    return item;
  }

  function getToken() {
    try {
      const stored = sessionStorage.getItem(STORAGE_KEY);
      if (stored) return stored;
    } catch {
      // 저장소를 쓸 수 없는 환경에서는 메모리 값만 사용한다.
    }
    return memoryToken;
  }

  function setToken(value) {
    const token = typeof value === 'string' ? value.trim() : '';
    memoryToken = token;
    try {
      if (token) sessionStorage.setItem(STORAGE_KEY, token);
      else sessionStorage.removeItem(STORAGE_KEY);
    } catch {
      // 저장소를 쓸 수 없으면 새로고침 시 다시 입력하게 된다.
    }
    updateLogoutButton();
  }

  function isAdminRequest(input) {
    try {
      const raw = typeof input === 'string'
        ? input
        : input && typeof input.url === 'string' ? input.url : String(input);
      const url = new URL(raw, location.href);
      if (url.origin !== location.origin) return false;
      const path = url.pathname.toLowerCase();
      return path === '/api/admin' || path.startsWith('/api/admin/');
    } catch {
      return false;
    }
  }

  function unauthorizedError() {
    const error = new Error('관리자 인증이 필요합니다.');
    error.unauthorized = true;
    return error;
  }

  async function adminFetch(input, init) {
    const options = init || {};
    if (!isAdminRequest(input)) return fetch(input, options);

    const headers = new Headers(options.headers || {});
    const token = getToken();
    if (token && !headers.has(TOKEN_HEADER)) headers.set(TOKEN_HEADER, token);

    const response = await fetch(input, Object.assign({}, options, { headers }));
    if (response.status === 401) {
      setToken('');
      showGate('관리자 토큰이 필요합니다.');
      throw unauthorizedError();
    }
    return response;
  }

  function ensureLogoutButton() {
    if (logoutButton) return;
    const host = document.querySelector('.topbar-actions');
    if (!host) return;
    logoutButton = node('button', 'btn btn-ghost hidden', '인증 해제');
    logoutButton.id = 'auth-logout-button';
    logoutButton.type = 'button';
    logoutButton.title = '저장된 관리자 토큰을 지우고 다시 인증합니다';
    logoutButton.addEventListener('click', () => {
      setToken('');
      location.reload();
    });
    host.appendChild(logoutButton);
  }

  function updateLogoutButton() {
    ensureLogoutButton();
    if (!logoutButton) return;
    const show = authRequired && Boolean(getToken());
    logoutButton.classList.toggle('hidden', !show);
  }

  async function verifyToken(token) {
    const response = await fetch(AUTH_CHECK_PATH, {
      cache: 'no-store',
      headers: { [TOKEN_HEADER]: token },
    });
    if (response.ok) return true;
    if (response.status === 401) return false;
    let message = `인증 확인 실패 (${response.status})`;
    try {
      const body = await response.json();
      if (body && body.error) message = body.error;
    } catch {
      // JSON 응답이 아니면 상태 코드만 표시한다.
    }
    throw new Error(message);
  }

  function showGate(message) {
    authRequired = true;
    updateLogoutButton();
    if (gateElement) {
      if (message && gateError) gateError.textContent = message;
      gateInput?.focus();
      return;
    }

    gateElement = node('div', 'auth-gate');
    gateElement.id = 'auth-gate';
    gateElement.setAttribute('role', 'dialog');
    gateElement.setAttribute('aria-modal', 'true');
    gateElement.setAttribute('aria-labelledby', 'auth-gate-title');

    const form = node('form', 'auth-card');
    form.id = 'auth-form';
    form.appendChild(node('div', 'auth-kicker', 'UpdateAgent LabManager'));
    const title = node('h2', 'auth-title', '관리자 인증');
    title.id = 'auth-gate-title';
    form.appendChild(title);
    form.appendChild(node('p', 'muted small auth-help',
      '서버에 설정된 관리자 토큰을 입력하세요. 토큰은 현재 브라우저 세션에만 보관되며 URL이나 서버 로그에 기록되지 않습니다.'));

    const label = node('label', 'auth-label', '관리자 토큰');
    label.htmlFor = 'auth-token-input';
    form.appendChild(label);

    gateInput = document.createElement('input');
    gateInput.id = 'auth-token-input';
    gateInput.className = 'auth-input';
    gateInput.type = 'password';
    gateInput.autocomplete = 'off';
    gateInput.autocapitalize = 'none';
    gateInput.spellcheck = false;
    gateInput.required = true;
    gateInput.placeholder = '관리자 토큰';
    form.appendChild(gateInput);

    gateError = node('div', 'auth-error', message || '');
    gateError.id = 'auth-error';
    gateError.setAttribute('role', 'alert');
    form.appendChild(gateError);

    gateButton = node('button', 'btn btn-primary auth-submit', '인증');
    gateButton.type = 'submit';
    form.appendChild(gateButton);

    form.addEventListener('submit', async (event) => {
      event.preventDefault();
      if (verifying) return;
      const token = gateInput.value.trim();
      if (!token) {
        gateError.textContent = '관리자 토큰을 입력하세요.';
        gateInput.focus();
        return;
      }

      verifying = true;
      gateButton.disabled = true;
      gateError.textContent = '';
      try {
        const valid = await verifyToken(token);
        if (!valid) {
          gateError.textContent = '관리자 토큰이 올바르지 않습니다.';
          gateInput.select();
          return;
        }
        setToken(token);
        location.reload();
      } catch (error) {
        gateError.textContent = error.message || '인증 확인에 실패했습니다.';
      } finally {
        verifying = false;
        if (gateButton && document.body.contains(gateButton)) gateButton.disabled = false;
      }
    });

    gateElement.appendChild(form);
    document.body.appendChild(gateElement);
    gateInput.focus();
  }

  async function init() {
    ensureLogoutButton();
    try {
      const response = await fetch('/api/health', { cache: 'no-store' });
      if (!response.ok) return;
      const info = await response.json();
      authRequired = info?.adminAuthRequired === true;
      updateLogoutButton();
      if (authRequired && !getToken()) {
        showGate('관리자 토큰을 입력하세요.');
      }
    } catch {
      // 서버 연결 실패는 각 화면의 기존 오류 표시에 맡긴다.
    }
  }

  window.UaAdminAuth = {
    adminFetch,
    getToken,
    init,
    isAdminRequest,
  };

  init();
})();
