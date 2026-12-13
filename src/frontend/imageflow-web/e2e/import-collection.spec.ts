import { expect, test } from '@playwright/test';

test('imports a JSON collection as a reviewable draft', async ({ page }) => {
  const input = { theme: 'Imported shoreline', prompts: ['A harbor at sunrise'] };
  const writes: string[] = [];
  await page.route('**/api/v1/**', async route => {
    const request = route.request();
    const path = new URL(request.url()).pathname;
    if (request.method() !== 'GET') writes.push(path);
    if (path.endsWith('/plans/import')) {
      expect(request.postDataJSON()).toEqual(input);
      await route.fulfill({ status: 201, json: {
        id: 'imported-plan', theme: input.theme, createdAt: '2026-12-13T00:00:00Z',
        prompts: [{ id: 'imported-prompt', planId: 'imported-plan', text: input.prompts[0] }],
      } });
    } else if (path.endsWith('/events')) {
      await route.fulfill({ contentType: 'text/event-stream', body: ': connected\n\n' });
    } else if (path.endsWith('/settings')) {
      await route.fulfill({ json: { provider: 'Mock', revision: 1, maxConcurrency: 2, estimatedCostPerImageUsd: 0 } });
    } else {
      await route.fulfill({ json: [] });
    }
  });

  await page.goto('/create');
  await page.getByLabel(/Language|语言/, { exact: true }).selectOption('en');
  const file = page.locator('input[type=file]');
  await file.setInputFiles({ name: 'bad.json', mimeType: 'application/json', buffer: Buffer.from('{') });
  await expect(page.getByRole('alert')).toHaveText('Choose a valid JSON file.');
  expect(writes).toEqual([]);

  const chooser = page.waitForEvent('filechooser');
  await page.getByRole('button', { name: 'Choose JSON file' }).click();
  await (await chooser).setFiles({
    name: 'collection.json', mimeType: 'application/json', buffer: Buffer.from(JSON.stringify(input)),
  });
  await expect(page).toHaveURL(/\/prompts\?plan=imported-plan$/);
  await expect(page.locator('textarea').first()).toHaveValue(input.prompts[0]);
  expect(writes).toEqual(['/api/v1/plans/import']);
});
