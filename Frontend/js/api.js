/**
 * Thin `fetch` wrapper for the Dongi API.
 *
 * The base URL and timeout are read from `window.DONGI_CONFIG` (see
 * `config.js`) at call time, so a deployment can change them without touching
 * application code. All non-2xx responses become `ApiError` instances with the
 * HTTP status and parsed payload attached. Messages are Persian (fa), matching
 * the rest of the UI.
 */

import { clearAuthToken, getAuthToken } from './auth.js';
import { showToast } from './toast.js';

const DEFAULT_API_BASE_URL = 'http://192.168.1.8:8082';
const DEFAULT_TIMEOUT_MS = 8000;
const FA_NUMBER = new Intl.NumberFormat('fa-IR');
const OFFLINE_MESSAGE =
  'شما آفلاین هستید؛ برای انجام این درخواست به اتصال اینترنت نیاز است.';

/** Centralized Persian messages for the statuses the UI handles generically. */
const API_ERROR_MESSAGES = {
  badRequest: 'درخواست نامعتبر است.',
  unauthorized: 'نشست شما منقضی شده است؛ لطفاً دوباره وارد شوید.',
  forbidden: 'شما اجازهٔ دسترسی به این بخش را ندارید.',
  notFound: 'مورد درخواستی پیدا نشد.',
  conflict: 'این مورد از قبل وجود دارد.',
  tooManyRequests: 'تلاش‌های بیش از حد؛ کمی بعد دوباره امتحان کنید.',
  serverError: 'سرور موقتاً در دسترس نیست. کمی بعد دوباره تلاش کنید.',
};

let redirectingToLogin = false;
const inFlightRequests = new Map();

/** Error thrown for network failures, timeouts, and non-2xx API responses. */
export class ApiError extends Error {
  constructor(message, { status = 0, payload = null, url = '', cause } = {}) {
    super(message, cause === undefined ? undefined : { cause });
    this.name = 'ApiError';
    this.status = status;
    this.payload = payload;
    this.url = url;
  }
}

/** Map an HTTP status to the shared Persian error message, if any. */
export function getStatusMessage(status) {
  if (status === 400) return API_ERROR_MESSAGES.badRequest;
  if (status === 401) return API_ERROR_MESSAGES.unauthorized;
  if (status === 403) return API_ERROR_MESSAGES.forbidden;
  if (status === 404) return API_ERROR_MESSAGES.notFound;
  if (status === 409) return API_ERROR_MESSAGES.conflict;
  if (status === 429) return API_ERROR_MESSAGES.tooManyRequests;
  if (status >= 500) return API_ERROR_MESSAGES.serverError;
  return '';
}

/** Resolve a user-facing message for a caught API/network error. */
export function getApiErrorMessage(error, fallback = '') {
  if (error instanceof ApiError) {
    if (error.status === 0 && error.message) return error.message;
    return getStatusMessage(error.status) || error.message || fallback;
  }

  return error instanceof Error && error.message ? error.message : fallback;
}

/** Resolved API settings, with defaults applied. */
export function getApiConfig() {
  const provided =
    (typeof window !== 'undefined' && window.DONGI_CONFIG) || {};
  const rawBase =
    typeof provided.apiBaseUrl === 'string' ? provided.apiBaseUrl.trim() : '';
  const timeout = Number(provided.requestTimeoutMs);

  return {
    apiBaseUrl: (rawBase || DEFAULT_API_BASE_URL).replace(/\/+$/, ''),
    requestTimeoutMs:
      Number.isFinite(timeout) && timeout > 0 ? timeout : DEFAULT_TIMEOUT_MS,
  };
}

/**
 * Build an absolute request URL for an API path.
 * @param {string} path e.g. `/health`
 * @param {Record<string, unknown>} [query]
 */
export function buildUrl(path, query) {
  const { apiBaseUrl } = getApiConfig();
  const suffix = path.startsWith('/') ? path : `/${path}`;
  const url = new URL(`${apiBaseUrl}${suffix}`);

  if (query && typeof query === 'object') {
    for (const [key, value] of Object.entries(query)) {
      if (value === undefined || value === null) continue;
      if (Array.isArray(value)) {
        for (const item of value) url.searchParams.append(key, String(item));
      } else {
        url.searchParams.set(key, String(value));
      }
    }
  }

  return url;
}

/**
 * Perform an API request and resolve with the parsed response body.
 *
 * @param {string} path
 * @param {object} [options]
 * @param {string} [options.method]
 * @param {HeadersInit} [options.headers]
 * @param {unknown} [options.body] Plain objects are JSON encoded.
 * @param {Record<string, unknown>} [options.query]
 * @param {AbortSignal} [options.signal]
 * @param {number} [options.timeoutMs]
 * @param {boolean} [options.dedupe] Set false to bypass duplicate-request coalescing.
 * @param {boolean} [options.silent] Suppress the automatic error toast.
 * @param {number[]} [options.silentStatuses] Statuses the caller handles itself.
 * @returns {Promise<any>}
 */
export function request(path, options = {}) {
  if (options.dedupe === false) return performRequest(path, options);

  let key = '';
  try {
    const method = String(options.method || 'GET').toUpperCase();
    const url = buildUrl(path, options.query).toString();
    const body = serializeBodyForDedupe(options.body);
    key = `${method} ${url} ${body}`;
  } catch {
    return performRequest(path, options);
  }

  const existing = inFlightRequests.get(key);
  if (existing) return existing;

  const pending = performRequest(path, options);
  inFlightRequests.set(key, pending);
  const cleanup = () => {
    if (inFlightRequests.get(key) === pending) inFlightRequests.delete(key);
  };
  pending.then(cleanup, cleanup);
  return pending;
}

function serializeBodyForDedupe(body) {
  if (body === undefined || body === null) return '';
  if (typeof body === 'string') return body;
  if (
    (typeof FormData !== 'undefined' && body instanceof FormData) ||
    (typeof Blob !== 'undefined' && body instanceof Blob)
  ) {
    return '';
  }
  try {
    return JSON.stringify(body);
  } catch {
    return '';
  }
}

async function performRequest(path, options = {}) {
  const {
    method = 'GET',
    headers,
    body,
    query,
    signal,
    timeoutMs,
    silentStatuses,
  } = options;
  const silent = new Set(
    Array.isArray(silentStatuses) ? silentStatuses : [],
  );

  const config = getApiConfig();
  const url = buildUrl(path, query);
  const controller = new AbortController();
  const effectiveTimeout =
    Number.isFinite(timeoutMs) && timeoutMs > 0
      ? timeoutMs
      : config.requestTimeoutMs;

  let timedOut = false;
  const timer = setTimeout(() => {
    timedOut = true;
    controller.abort();
  }, effectiveTimeout);

  const requestHeaders = new Headers({ Accept: 'application/json' });
  if (headers) {
    new Headers(headers).forEach((value, key) => {
      requestHeaders.set(key, value);
    });
  }

  let payload = body;
  const isRawBody =
    body === undefined ||
    body === null ||
    typeof body === 'string' ||
    (typeof FormData !== 'undefined' && body instanceof FormData) ||
    (typeof Blob !== 'undefined' && body instanceof Blob);
  if (!isRawBody) {
    payload = JSON.stringify(body);
    if (!requestHeaders.has('Content-Type')) {
      requestHeaders.set('Content-Type', 'application/json');
    }
  }

  try {
    // `navigator.onLine === false` lets us fail fast with a clear offline
    // message instead of waiting for the request timeout.
    if (typeof navigator !== 'undefined' && navigator.onLine === false) {
      throw new ApiError(OFFLINE_MESSAGE, { url: url.toString() });
    }

    const response = await fetch(url, {
      method,
      headers: requestHeaders,
      body: payload,
      signal: combineSignals(signal, controller.signal),
      credentials: 'omit',
      cache: 'no-store',
    });

    const data = await parseResponse(response);

    if (!response.ok) {
      throw new ApiError(
        getStatusMessage(response.status) || errorMessage(response, data),
        {
          status: response.status,
          payload: data,
          url: url.toString(),
        },
      );
    }

    return data;
  } catch (error) {
    let apiError = error;

    if (!(apiError instanceof ApiError)) {
      if (timedOut) {
        apiError = new ApiError(
          `API دنگی در ${FA_NUMBER.format(
            Math.round(effectiveTimeout / 1000),
          )} ثانیه پاسخ نداد.`,
          { url: url.toString(), cause: error },
        );
      } else if (error && error.name === 'AbortError') {
        apiError = new ApiError('درخواست لغو شد.', {
          url: url.toString(),
          cause: error,
        });
      } else if (typeof navigator !== 'undefined' && navigator.onLine === false) {
        apiError = new ApiError(OFFLINE_MESSAGE, {
          url: url.toString(),
          cause: error,
        });
      } else {
        apiError = new ApiError(
          `دسترسی به API دنگی در ${config.apiBaseUrl} ممکن نشد. آیا بک‌اند در حال اجراست؟`,
          { url: url.toString(), cause: error },
        );
      }
    }

    // Every request failure surfaces as a toast unless the caller explicitly
    // opts out (or handles that status itself, e.g. login's inline 401).
    if (
      options.silent !== true &&
      apiError.status !== 401 &&
      !silent.has(apiError.status)
    ) {
      showToast(apiError.message, 'error');
    }

    throw apiError;
  } finally {
    clearTimeout(timer);
  }
}

/** Clear the local session and send an expired session back to login. */
function redirectToLogin() {
  if (redirectingToLogin) return;
  redirectingToLogin = true;
  clearAuthToken();

  if (typeof window === 'undefined') return;
  const hash = window.location.hash.startsWith('#/')
    ? window.location.hash
    : '#/groups';
  const next = `groups.html${hash}`;
  window.location.replace(`login.html?next=${encodeURIComponent(next)}`);
}

/**
 * Liveness probe exposed by the backend scaffold (issue #1).
 * @param {object} [options]
 */
export function getHealth(options = {}) {
  return request('/health', { ...options, method: 'GET' });
}

/**
 * Ask the API to SMS a six-digit login code.
 * @param {string} phone E.164 number, e.g. `+989121234567`.
 * @param {object} [options]
 * @returns {Promise<{ message?: string }>}
 */
export function requestLoginCode(phone, options = {}) {
  return request('/auth/request-code', {
    ...options,
    method: 'POST',
    body: { phone },
  });
}

/**
 * Redeem a login code. Resolves with `{ token, user }` on success.
 * @param {string} phone E.164 number.
 * @param {string} code Six-digit SMS code.
 * @param {object} [options]
 * @returns {Promise<{ token: string, user?: { id?: string, phone?: string } }>}
 */
export function verifyLoginCode(phone, code, options = {}) {
  return request('/auth/verify-code', {
    ...options,
    method: 'POST',
    body: { phone, code },
  });
}

/**
 * Send an authenticated request. The stored JWT is attached as a bearer token
 * at call time; a missing token leaves the request unauthenticated so the API
 * can answer `401` and the page can redirect to login.
 */
function authenticatedRequest(path, options = {}) {
  const headers = new Headers(options.headers);
  const token = getAuthToken();

  if (token) {
    headers.set('Authorization', `Bearer ${token}`);
  }

  return request(path, { ...options, headers }).catch((error) => {
    if (error instanceof ApiError && error.status === 401) {
      redirectToLogin();
    }
    throw error;
  });
}

/**
 * List the groups the signed-in user belongs to, newest first.
 * @param {object} [options]
 * @returns {Promise<Array<{ id: string, name: string, ownerId: string, memberIds: string[], createdAt: string }>>}
 */
export function listGroups(options = {}) {
  return authenticatedRequest('/groups', { ...options, method: 'GET' });
}

/**
 * Create a group. The caller becomes its owner and first member.
 * @param {string} name
 * @param {object} [options]
 */
export function createGroup(name, options = {}) {
  return authenticatedRequest('/groups', {
    ...options,
    method: 'POST',
    body: { name },
  });
}

/**
 * Join a group with its invite code. Joining twice is safe.
 * @param {string} inviteCode
 * @param {object} [options]
 */
export function joinGroup(inviteCode, options = {}) {
  return authenticatedRequest('/groups/join', {
    ...options,
    method: 'POST',
    body: { inviteCode },
  });
}

/**
 * Read one group. Only members may read it.
 * @param {string} id
 * @param {object} [options]
 */
export function getGroup(id, options = {}) {
  return authenticatedRequest(`/groups/${encodeURIComponent(id)}`, {
    ...options,
    method: 'GET',
  });
}

/**
 * Read a group's invite code and shareable join URL.
 * @param {string} id
 * @param {object} [options]
 */
export function getGroupInvite(id, options = {}) {
  return authenticatedRequest(
    `/groups/${encodeURIComponent(id)}/invite`,
    { ...options, method: 'GET' },
  );
}

/**
 * Read the expenses of a group, newest first. Only members may read them.
 *
 * The list items are lean (`id`, `title`, `amount`, `payerId`, `createdAt`,
 * `memberCount`); split details live on the expense-detail endpoint.
 *
 * @param {string} id
 * @param {object} [options]
 * @returns {Promise<Array<{ id: string, title: string, amount: number, payerId: string, createdAt: string, memberCount?: number }>>}
 */
export function listGroupExpenses(id, options = {}) {
  return authenticatedRequest(
    `/groups/${encodeURIComponent(id)}/expenses`,
    {
      ...options,
      method: 'GET',
      // Older deployments may not expose the endpoint yet; the page falls back
      // to its empty state for these statuses, so do not toast them.
      silentStatuses: [404, 405, 501],
    },
  );
}

/**
 * Read one expense, including the split detail the group list omits.
 *
 * `GET /groups/{id}/expenses/{expenseId}` is member-only; non-members get
 * `403` and unknown groups or expenses get `404`. Besides the lean list fields,
 * the payload carries `description` and one row per included member in
 * `splits` (each `{ userId, amount }`, integer Rials). The server applies the
 * same equal-split remainder rule the client previews with, so the shares add
 * back up to `amount`.
 *
 * @param {string} id Group id.
 * @param {string} expenseId
 * @param {object} [options]
 * @returns {Promise<{ id?: string, title?: string, description?: string | null, amount?: number, payerId?: string, createdAt?: string, splits?: Array<{ userId?: string, memberId?: string, amount?: number, share?: number }> }>}
 */
export function getGroupExpense(id, expenseId, options = {}) {
  return authenticatedRequest(
    `/groups/${encodeURIComponent(id)}/expenses/${encodeURIComponent(
      expenseId,
    )}`,
    { ...options, method: 'GET' },
  );
}

/**
 * Add an expense to a group.
 *
 * `amount` is an integer number of Rials. `payerId` and every entry in
 * `memberIds` must belong to the group; the payer is also one of the split
 * members. Only members may add an expense. Resolves with the created expense
 * on `201 Created`.
 *
 * @param {string} id Group id.
 * @param {object} expense
 * @param {string} expense.title
 * @param {string} [expense.description]
 * @param {number} expense.amount Integer Rials, greater than zero.
 * @param {string} expense.payerId
 * @param {string[]} expense.memberIds
 * @param {object} [options]
 */
export function createGroupExpense(id, expense, options = {}) {
  return authenticatedRequest(
    `/groups/${encodeURIComponent(id)}/expenses`,
    { ...options, method: 'POST', body: expense },
  );
}

async function parseResponse(response) {
  if (response.status === 204 || response.status === 205) return null;

  const contentType = response.headers.get('content-type') || '';
  if (contentType.includes('json')) {
    try {
      return await response.json();
    } catch {
      return null;
    }
  }

  const text = await response.text();
  return text || null;
}

function errorMessage(response, data) {
  if (data && typeof data === 'object') {
    const candidate = data.detail || data.title || data.message || data.error;
    if (typeof candidate === 'string' && candidate.trim()) {
      return candidate.trim();
    }
  }
  if (typeof data === 'string' && data.trim()) return data.trim();
  return `درخواست به API دنگی با وضعیت ${FA_NUMBER.format(response.status)} شکست خورد.`;
}

function combineSignals(external, internal) {
  if (!external) return internal;

  if (
    typeof AbortSignal !== 'undefined' &&
    typeof AbortSignal.any === 'function'
  ) {
    return AbortSignal.any([external, internal]);
  }

  if (external.aborted) {
    internal.abort(external.reason);
    return internal;
  }

  external.addEventListener('abort', () => internal.abort(external.reason), {
    once: true,
  });
  return internal;
}
