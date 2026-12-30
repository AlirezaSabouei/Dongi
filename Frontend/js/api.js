/**
 * Thin `fetch` wrapper for the Dongi API.
 *
 * The base URL and timeout are read from `window.DONGI_CONFIG` (see
 * `config.js`) at call time, so a deployment can change them without touching
 * application code. All non-2xx responses become `ApiError` instances with the
 * HTTP status and parsed payload attached. Messages are Persian (fa), matching
 * the rest of the UI.
 */

import { getAuthToken } from './auth.js';

const DEFAULT_API_BASE_URL = 'http://192.168.1.8:8082';
const DEFAULT_TIMEOUT_MS = 8000;
const FA_NUMBER = new Intl.NumberFormat('fa-IR');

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
 * @returns {Promise<any>}
 */
export async function request(path, options = {}) {
  const {
    method = 'GET',
    headers,
    body,
    query,
    signal,
    timeoutMs,
  } = options;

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
      throw new ApiError(errorMessage(response, data), {
        status: response.status,
        payload: data,
        url: url.toString(),
      });
    }

    return data;
  } catch (error) {
    if (error instanceof ApiError) throw error;

    if (timedOut) {
      throw new ApiError(
        `API دنگی در ${FA_NUMBER.format(
          Math.round(effectiveTimeout / 1000),
        )} ثانیه پاسخ نداد.`,
        { url: url.toString(), cause: error },
      );
    }

    if (error && error.name === 'AbortError') {
      throw new ApiError('درخواست لغو شد.', {
        url: url.toString(),
        cause: error,
      });
    }

    throw new ApiError(
      `دسترسی به API دنگی در ${config.apiBaseUrl} ممکن نشد. آیا بک‌اند در حال اجراست؟`,
      { url: url.toString(), cause: error },
    );
  } finally {
    clearTimeout(timer);
  }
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

  return request(path, { ...options, headers });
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
    { ...options, method: 'GET' },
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
