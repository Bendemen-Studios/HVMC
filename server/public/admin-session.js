// Shared admin-session lifecycle. Background checks never renew the idle timeout.
(() => {
  const key = 'hvmc_admin_session';
  const challengeKey = 'hvmc_admin_challenge';
  let redirecting = false;
  function expire(token) {
    if (redirecting) return;
    const current = localStorage.getItem(key) || '';
    // A response for an old token must not clear a newer login in another tab.
    if (current && current !== token) return;
    redirecting = true;
    localStorage.removeItem(key);
    sessionStorage.removeItem(challengeKey);
    location.replace('/admin?session=expired');
  }
  async function request(url, options = {}, token = localStorage.getItem(key) || '') {
    if (!token) {
      expire(token);
      throw new Error('Je sessie is verlopen. Log opnieuw in.');
    }
    const headers = new Headers(options.headers || {});
    headers.set('Authorization', 'Bearer ' + token);
    const response = await fetch(url, { ...options, headers, cache: 'no-store' });
    if (response.status === 401) {
      expire(token);
      throw new Error('Je sessie is verlopen. Log opnieuw in.');
    }
    return response;
  }
  async function check(token) {
    const response = await request('/v1/admin/me', { headers: { 'X-HVMC-Background': '1' } }, token);
    if (!response.ok) throw new Error('Sessiecontrole tijdelijk niet beschikbaar.');
    const data = await response.json();
    if (data.authenticated !== true) throw new Error('Ongeldige sessiecontrole.');
    return data;
  }
  async function logout() {
    const token = localStorage.getItem(key) || '';
    const headers = token ? { Authorization: 'Bearer ' + token } : {};
    const response = await fetch('/v1/admin/logout', {method:'POST', headers, cache:'no-store'});
    if (!response.ok && response.status !== 401) throw new Error('Uitloggen mislukt. Probeer opnieuw.');
    if (localStorage.getItem(key) && localStorage.getItem(key) !== token) return;
    redirecting = true;
    localStorage.removeItem(key);
    sessionStorage.removeItem(challengeKey);
    location.replace('/admin');
  }
  function watch(getToken) {
    let checking = false;
    async function tick() {
      const token = getToken();
      if (!token || redirecting || checking) return;
      checking = true;
      try { await check(token); }
      catch { /* Network errors are not evidence of an expired session. */ }
      finally { checking = false; }
    }
    setInterval(tick, 15000);
    window.addEventListener('focus', tick);
    document.addEventListener('visibilitychange', () => { if (!document.hidden) tick(); });
    window.addEventListener('storage', event => {
      if (event.key !== key || !getToken() || redirecting) return;
      if (!event.newValue) expire(getToken());
      else if (event.newValue !== getToken()) {
        redirecting = true;
        location.replace('/admin');
      }
    });
  }
  window.HvmcAdminSession = { request, check, watch, logout, get redirecting() { return redirecting; } };
})();
