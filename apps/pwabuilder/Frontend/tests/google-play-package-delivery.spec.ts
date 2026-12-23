import { Download, expect, test } from '@playwright/test';
import { readFile } from 'node:fs/promises';
import { createServer, IncomingHttpHeaders, Server } from 'node:http';

const service = 'http://localhost:5858';
const jobId = 'googleplaypackagejob:example.com:delivery-recovery';
const token = 'a'.repeat(43);
let downloadServer: Server | undefined;

test.use({ launchOptions: { ignoreDefaultArgs: ['--disable-popup-blocking'] } });
test.afterEach(async () => {
  if (downloadServer?.listening) {
    downloadServer.closeAllConnections();
    await new Promise<void>((resolve, reject) => downloadServer!.close(error => error ? reject(error) : resolve()));
  }
});

test('four HTTP 200 body failures can recover through a native browser download', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  const events: Record<string, unknown>[] = [];
  const nativeRequests: { method: string | undefined; url: URL; headers: IncomingHttpHeaders; body: string }[] = [];
  let delayConfiguration = false;
  // Use a real attachment response: WebKit's intercepted responses omit download completion events.
  downloadServer = createServer((request, response) => {
    let body = '';
    request.setEncoding('utf8');
    request.on('data', chunk => body += chunk);
    request.on('end', () => {
      const url = new URL(request.url || '/', service);
      if (url.pathname === '/downloadPackageZip') {
        nativeRequests.push({ method: request.method, url, headers: request.headers, body });
        response.writeHead(200, {
          'content-disposition': 'attachment; filename="example.zip"',
          'cache-control': 'no-store', 'content-type': 'application/zip',
        }).end('synthetic zip bytes');
      } else {
        response.writeHead(404).end();
      }
    });
  });
  await new Promise<void>((resolve, reject) => {
    downloadServer!.once('error', reject);
    downloadServer!.listen(5858, '127.0.0.1', resolve);
  });
  await page.route('**/packaging-test', route => route.fulfill({
    contentType: 'text/html', body: '<!doctype html><html lang="en"><title>Packaging test</title><body></body></html>'
  }));
  await page.route('**/api/packaging/config', async route => {
    if (delayConfiguration) await new Promise(resolve => setTimeout(resolve, 6000));
    await route.fulfill({ json: { androidPackageGeneratorUrl: service } });
  });
  await page.route(`${service}/packageJobDiagnostics**`, async route => {
    if (route.request().method() !== 'OPTIONS') events.push(...route.request().postDataJSON());
    await route.fulfill({
      status: 204,
      headers: { 'access-control-allow-origin': '*', 'access-control-allow-headers': '*' },
    });
  });
  page.context().on('request', request => {
    if (new URL(request.url()).pathname === '/downloadPackageZip') {
      expect(request.isNavigationRequest()).toBe(true);
    }
  });
  await page.goto('/packaging-test');
  await page.evaluate(async ({ id, accessToken }) => {
    const originalFetch = window.fetch;
    let bodyFailures = 0;
    window.fetch = async (...args) => {
      if (String(args[0]).includes('/downloadPackageZip')) {
        bodyFailures++;
        Reflect.set(window, 'bodyFailures', bodyFailures);
        return new Response(new ReadableStream({
          start(controller) { controller.error(new TypeError('Synthetic interrupted ZIP response')); }
        }), { status: 200 });
      }
      return originalFetch(...args);
    };
    const modulePath = '/src/script/pages/google-play-packaging-status.ts';
    await import(/* @vite-ignore */ modulePath);
    localStorage.setItem(`package-owner:${id}`, accessToken);
    const element = document.createElement('google-play-packaging-status');
    document.body.append(element);
    Reflect.set(element, 'job', {
      id, supportReference: 'bb16f976-b71c-4658-8d83-1e1a36dc0abc',
      pwaUrl: 'https://example.com', analysisId: null, status: 'Completed',
      createdAt: new Date().toISOString(), retryCount: 0, name: 'Example',
      logs: [], errors: [], downloadAvailable: true,
    });
    Reflect.set(element, 'autoDownloadRetryDelayMs', 0);
    await Reflect.get(element, 'jobCompleted').call(element, Reflect.get(element, 'job'));
  }, { id: jobId, accessToken: token });
  await page.getByRole('button', { name: 'Retry download', exact: true }).click();
  await expect.poll(() => page.evaluate(() => Reflect.get(window, 'bodyFailures'))).toBe(4);
  await expect.poll(() => events.filter(event => event.event === 'download-failed').length).toBe(4);
  expect(events.filter(event => event.event === 'download-failed').every(event =>
    event.phase === 'body' && event.status === 200 && ['TypeError', 'AbortError'].includes(String(event.errorName))
  )).toBe(true);
  expect(events.some(event => event.event === 'download-handoff')).toBe(false);
  expect(await page.locator('.card-footer').evaluate(footer => footer.scrollWidth <= footer.clientWidth)).toBe(true);

  // Configuration may take longer than the browser's transient user activation.
  delayConfiguration = true;
  const downloadPromise = new Promise<Download>(resolve => {
    page.once('download', resolve);
    page.context().on('page', popup => popup.once('download', resolve));
  });
  await page.getByRole('button', { name: 'Download directly', exact: true }).click();
  await expect.poll(() => nativeRequests.length, { timeout: 15000 }).toBe(1);
  const download = await downloadPromise;
  expect(download.suggestedFilename()).toBe('example.zip');
  expect(await download.failure()).toBeNull();
  expect(await readFile((await download.path())!, 'utf8')).toBe('synthetic zip bytes');
  const request = nativeRequests[0];
  expect(request.method).toBe('POST');
  expect(request.url.searchParams.get('id')).toBe(jobId);
  expect(request.url.searchParams.has('authorization')).toBe(false);
  expect(request.url.toString()).not.toContain(token);
  expect(request.headers.referer).toBeUndefined();
  expect(new URLSearchParams(request.body).get('authorization')).toBe(`Bearer ${token}`);
  expect(page.url()).toContain('/packaging-test');
  await expect.poll(() => events.filter(event => event.event === 'download-handoff').length).toBe(1);
  const handoff = events.find(event => event.event === 'download-handoff');
  expect(handoff?.phase).toBe('handoff');
  expect(handoff?.bytes).toBeUndefined();
  expect(events.some(event => event.event === 'download-body-read')).toBe(false);
  await expect(page.getByRole('button', { name: 'Download directly', exact: true })).toBeVisible();
  await expect(page.getByText('Package created successfully. Download has begun.', { exact: true })).toHaveCount(0);
  expect(JSON.stringify(events)).not.toContain(token);
  expect(JSON.stringify(events)).not.toContain('https://');
  expect(await page.locator('form').count()).toBe(0);
});

for (const failure of ['configuration', 'authorization'] as const) {
  test(`direct download surfaces ${failure} failure without navigating away`, async ({ page }) => {
    await page.route('**/packaging-test', route => route.fulfill({
      contentType: 'text/html', body: '<!doctype html><html lang="en"><title>Packaging test</title><body></body></html>'
    }));
    await page.route('**/api/packaging/config', route => route.fulfill({
      status: failure === 'configuration' ? 503 : 200,
      json: { androidPackageGeneratorUrl: service }
    }));
    await page.goto('/packaging-test');
    await page.evaluate(async () => {
      const modulePath = '/src/script/pages/google-play-packaging-status.ts';
      await import(/* @vite-ignore */ modulePath);
      const element = document.createElement('google-play-packaging-status');
      document.body.append(element);
      Reflect.set(element, 'job', {
        id: 'googleplaypackagejob:example.com:missing-access',
        supportReference: 'bb16f976-b71c-4658-8d83-1e1a36dc0abc',
        pwaUrl: 'https://example.com', analysisId: null, status: 'Completed',
        createdAt: new Date().toISOString(), retryCount: 0, name: 'Example',
        logs: [], errors: [], downloadAvailable: true,
      });
      Reflect.set(element, 'hasDownloadFailed', true);
      Reflect.set(element, 'hasFailed', true);
    });
    await page.getByRole('button', { name: 'Download directly', exact: true }).click();
    await expect(page.getByText(failure === 'configuration'
      ? /Android packaging configuration is unavailable/
      : /This job is only accessible in the browser profile and site that created it/
    )).toBeVisible();
    expect(page.url()).toContain('/packaging-test');
    await expect(page.getByRole('button', { name: 'Retry download', exact: true })).toBeEnabled();
    expect(await page.locator('form').count()).toBe(0);
  });
}
