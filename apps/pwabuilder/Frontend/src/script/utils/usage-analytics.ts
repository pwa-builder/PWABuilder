type UsageBrowser = Pick<Window, 'localStorage' | 'crypto'>;
const visitorKey = 'pwabuilder-usage-visitor';
const visitDayKey = 'pwabuilder-usage-visit-day';
const visitorHeader = 'x-pwabuilder-visitor-id';

export function getVisitorId(browser: UsageBrowser = window): string | undefined {
  try {
    const stored = browser.localStorage.getItem(visitorKey);
    if (stored && /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i.test(stored) &&
      stored !== '00000000-0000-0000-0000-000000000000') {
      return stored.toLowerCase();
    }
    const id = browser.crypto.randomUUID();
    browser.localStorage.setItem(visitorKey, id);
    return id;
  } catch {
    console.warn('Usage analytics skipped: persistent browser storage is unavailable.');
    return undefined;
  }
}

export function getUsageHeaders(browser: UsageBrowser = window): Record<string, string> {
  const id = getVisitorId(browser);
  return id ? { [visitorHeader]: id } : {};
}

export async function recordVisit(browser: UsageBrowser = window, request: typeof fetch = fetch): Promise<void> {
  const headers = getUsageHeaders(browser);
  if (!headers[visitorHeader]) {
    return;
  }
  try {
    const day = new Date().toISOString().slice(0, 10);
    if (browser.localStorage.getItem(visitDayKey) === day) {
      return;
    }
    const response = await request('/api/usage/visit', {
      method: 'POST', headers, credentials: 'omit', cache: 'no-store', redirect: 'error',
      signal: AbortSignal.timeout(10_000),
    });
    if (!response.ok) {
      throw new Error('Visit recording failed.');
    }
    browser.localStorage.setItem(visitDayKey, day);
  } catch {
    console.warn('Usage analytics could not record this visit.');
  }
}
