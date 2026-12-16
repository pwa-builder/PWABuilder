import { expect, test } from '@playwright/test';
import type { Analysis, PwaCapability } from '../src/script/pages/app-report.api';

const capabilityDefinitions: Pick<PwaCapability, 'id' | 'category' | 'level' | 'field'>[] = [
  { id: 'Name', category: 'WebAppManifest', level: 'Required', field: 'name' },
  { id: 'HasServiceWorker', category: 'ServiceWorker', level: 'Recommended', field: null },
  { id: 'Shortcuts', category: 'WebAppManifest', level: 'Feature', field: 'shortcuts' },
];
const capabilities: PwaCapability[] = capabilityDefinitions.map(capability => ({
  ...capability,
  featureName: null, featureIcon: null, description: '', todoAction: '',
  isFieldExistenceCheck: true, learnMoreUrl: null, imageUrl: null,
  status: 'InProgress', errorMessage: null,
}));

const analysis: Analysis = {
  id: 'analysis:example.com:report-test',
  url: 'https://example.com/',
  createdAt: '2026-12-15T00:00:00Z',
  lastModifiedAt: '2026-12-15T00:00:01Z',
  duration: null, status: 'Processing', error: null,
  webManifest: null, serviceWorker: null, lighthouseReport: null,
  logs: [], canPackage: false, capabilities,
};

for (const failure of ['enqueue', 'poll', 'worker', 'empty-worker'] as const) {
  test(`${failure} failure clears report loading and supports a successful retry`, async ({ page }) => {
    let recover = false;
    let failedResponses = 0;
    let polls = 0;
    await page.route('**/*', async route => {
      const url = new URL(route.request().url());
      if (url.origin !== 'http://127.0.0.1:5182') {
        await route.abort();
        return;
      }
      if (url.pathname === '/reportcard') {
        await route.fulfill({
          contentType: 'text/html',
          body: `<!doctype html><html lang="en"><title>Report test</title><body>
            <script type="module">
              import '/src/script/pages/app-report.ts';
              document.body.append(document.createElement('app-report'));
            </script>
          </body></html>`,
        });
      } else if (url.pathname === '/api/analyses/enqueue') {
        if (failure === 'enqueue' && !recover) {
          await route.fulfill({ status: 500, body: '' });
          failedResponses++;
        } else {
          await route.fulfill({ body: analysis.id });
        }
      } else if (url.pathname === '/api/analyses') {
        if (recover) {
          await route.fulfill({ json: {
            ...analysis, status: 'Completed', lastModifiedAt: '2026-12-15T00:00:03Z',
            capabilities: capabilities.map(capability => ({ ...capability, status: 'Passed' })),
            webManifest: {
              url: 'https://example.com/manifest.json', manifest: { name: 'Example app' },
              manifestRaw: '{"name":"Example app"}', appIcon: '/assets/icons/icon_512.png',
            },
            canPackage: true,
          } });
        } else if (failure === 'poll') {
          await route.fulfill({ status: 500, body: '' });
          failedResponses++;
        } else if (polls++ === 0) {
          await route.fulfill({ json: analysis });
        } else {
          await route.fulfill({ json: {
            ...analysis, status: 'Failed', lastModifiedAt: '2026-12-15T00:00:02Z',
            error: 'Analysis worker failed', logs: ['Analysis stopped'],
            capabilities: failure === 'empty-worker' ? [] : capabilities,
          } });
          failedResponses++;
        }
      } else if (url.pathname.startsWith('/api/')) {
        await route.fulfill({ status: 204 });
      } else {
        await route.continue();
      }
    });

    await page.goto('/reportcard?site=https%3A%2F%2Fexample.com%2F');
    const report = page.locator('app-report');
    const loaders = report.locator('wa-skeleton:visible, wa-spinner:visible, .loader:visible, .loader-round:visible, .proxy-loader:visible');
    await expect(loaders.first()).toBeVisible();
    await expect.poll(() => failedResponses, { timeout: 15000 }).toBe(failure === 'enqueue' ? 2 : 1);
    await expect(loaders).toHaveCount(0);
    await expect(report.getByRole('alert')).toBeVisible();
    await expect(report.locator('wa-progress-ring')).toHaveCount(0);

    if (failure === 'worker' || failure === 'empty-worker') {
      await expect(report.locator('.analysis-error-dialog')).toHaveAttribute('open', '');
      await page.keyboard.press('Escape');
    }

    recover = true;
    await report.getByRole('alert').getByRole('button', { name: 'Try again', exact: true }).click();
    await expect(report.getByRole('alert')).toHaveCount(0);
    await expect(loaders.first()).toBeVisible();
    await expect(report.locator('#site-name')).toContainText('Example app');
    await expect(report.locator('#manifestProgressRing')).toHaveAttribute('value', '100');
    await expect(loaders).toHaveCount(0);
    await expect(report.locator('#pfs')).toBeEnabled();
  });
}
