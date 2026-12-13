import { test, expect } from '@playwright/test';

test('model, ratio and custom dimensions can be reviewed and saved', async ({ page }) => {
  let settings = {
    provider: 'OpenAICompatible', promptModel: 'gpt-6-luna', imageModel: 'gpt-image-2.6-flare',
    promptModels: ['gpt-6-luna', 'gpt-6.1-terra', 'gpt-6.2-sol'],
    gateway: {
      baseUrl: 'https://original.example/v1/',
      promptModels: ['gpt-6-luna', 'gpt-6.1-terra', 'gpt-6.2-sol'],
      imageModels: ['gpt-image-2.6-flare', 'gpt-image-2.5-flare'],
    },
    defaults: {
      promptModel: 'gpt-6.2-sol', imageModel: 'gpt-image-2.6-flare', imageSize: '1024x1024',
      imageQuality: 'medium', imageComplexity: 'high', maxConcurrency: 3, maxAttempts: 2,
    },
    maxConcurrency: 2, maxAttempts: 3, estimatedCostPerImageUsd: 0, revision: 1, estimateConfirmed: true,
    imageSize: '1024x1024', imageQuality: 'medium', imageComplexity: 'high', outputFormat: 'png',
    imageCapabilities: ['gpt-image-2.6-flare', 'gpt-image-2.6-sunburst', 'gpt-image-2.5-flare', 'gpt-image-2.5-sunburst'].map(model => ({
      model, sizes: ['1024x1024', '1536x1024', '1024x1536'], qualities: ['low', 'medium', 'high', 'xhigh', 'max'],
      complexities: model.includes('2.5') ? ['none'] : ['low', 'medium', 'high'], formats: ['png'], customDimensions: true,
    })),
  };
  // Intercept every application request; never send planning, jobs or settings writes to the real service.
  await page.route('**/api/v1/**', async route => {
    const path = new URL(route.request().url()).pathname;
    if (path.endsWith('/settings')) {
      if (route.request().method() === 'PUT') settings = { ...settings, ...route.request().postDataJSON(), revision: settings.revision + 1 };
      await route.fulfill({ json: settings });
    } else if (path.endsWith('/settings/gateway')) {
      expect(route.request().method()).toBe('PUT');
      const gateway = route.request().postDataJSON();
      expect(gateway).toEqual({
        baseUrl: 'https://updated.example/custom/v1',
        promptModels: ['gpt-6.1-terra', 'gpt-6.3-astra'],
        imageModels: ['gpt-image-2.5-flare'],
      });
      settings = { ...settings, gateway, promptModels: gateway.promptModels, revision: settings.revision + 1 };
      await route.fulfill({ json: settings });
    } else if (path.endsWith('/events')) await route.fulfill({ contentType: 'text/event-stream', body: 'event: jobs\ndata: []\n\n' });
    else await route.fulfill({ json: [] });
  });
  await page.addInitScript(() => localStorage.setItem('imageflow.language', 'zh'));
  await page.goto('/');
  // Select through the normal language control so the test does not depend on storage-key internals.
  await page.getByLabel(/Language|语言/, { exact: true }).selectOption('zh');
  await page.getByRole('button', { name: '引擎设置' }).click();
  await page.getByRole('button', { name: '使用配置默认值' }).click();
  await expect(page.getByRole('combobox', { name: '提示词模型' })).toContainText('gpt-6.2-sol');
  await expect(page.getByLabel('单图最大尝试次数')).toHaveValue('2');
  expect(settings.promptModel).toBe('gpt-6-luna');
  await page.getByRole('combobox', { name: '提示词模型' }).click();
  await page.getByRole('option', { name: 'gpt-6.1-terra', exact: true }).click();
  await page.getByRole('combobox', { name: '图像模型' }).click();
  await page.getByRole('option', { name: 'gpt-image-2.5-flare', exact: true }).click();
  await expect(page.getByRole('combobox', { name: '复杂度' })).toBeDisabled();
  await page.getByRole('combobox', { name: '分辨率与画面比例' }).click();
  await page.getByRole('option', { name: '1536x864 · 16:9', exact: true }).click();
  await page.getByRole('combobox', { name: '质量', exact: true }).click();
  await page.getByRole('option', { name: '超高', exact: true }).click();
  await page.getByRole('button', { name: '保存设置', exact: true }).click();
  await expect(page.getByRole('dialog')).toHaveCount(0);
  expect(settings.promptModel).toBe('gpt-6.1-terra');
  expect(settings.maxConcurrency).toBe(3);
  expect(settings.maxAttempts).toBe(2);
  expect(settings.imageModel).toBe('gpt-image-2.5-flare'); expect(settings.imageSize).toBe('1536x864');
  expect(settings.imageQuality).toBe('xhigh'); expect(settings.imageComplexity).toBe('none');
  await page.reload();
  await page.getByRole('button', { name: '引擎设置' }).click();
  await expect(page.getByRole('combobox', { name: '提示词模型' })).toContainText('gpt-6.1-terra');
  await expect(page.getByRole('combobox', { name: '图像模型' })).toContainText('gpt-image-2.5-flare');
  await page.getByRole('combobox', { name: '分辨率与画面比例' }).click();
  await page.getByRole('option', { name: '自定义宽高', exact: true }).click();
  await page.getByLabel('宽度（像素）').fill('1025');
  await expect(page.getByRole('button', { name: '保存设置', exact: true })).toBeDisabled();
  await page.getByLabel('宽度（像素）').fill('1536');
  await page.getByLabel('高度（像素）').fill('864');
  await expect(page.getByRole('button', { name: '保存设置', exact: true })).toBeEnabled();
  await page.setViewportSize({ width: 390, height: 844 });
  await expect(page.locator('body')).toHaveJSProperty('scrollWidth', 390);
  await page.screenshot({ path: '../../../.cache/settings-generation-mobile.png' });
  await page.getByRole('button', { name: '编辑网关' }).click();
  await expect(page.getByLabel('网关基础地址')).toHaveValue('https://original.example/v1/');
  await page.getByLabel('网关基础地址').fill('https://updated.example/custom/v1');
  await page.getByLabel('可用提示词模型').fill('gpt-6.1-terra\ngpt-6.3-astra');
  await page.getByLabel('可用图像模型').fill('gpt-image-2.5-flare');
  await page.getByRole('button', { name: '保存网关' }).click();
  await expect(page.getByText('https://updated.example/custom/v1')).toBeVisible();
  await page.getByRole('combobox', { name: '提示词模型' }).click();
  await expect(page.getByRole('option', { name: 'gpt-6.3-astra' })).toBeVisible();
  await expect(page.getByRole('option', { name: 'gpt-6-luna' })).toHaveCount(0);
});

test('a fresh workspace can configure a gateway and enter a masked key', async ({ page }) => {
  let settings = { provider: 'Mock', revision: 1, maxConcurrency: 2,
    estimatedCostPerImageUsd: 0, imageModel: 'mock-svg', imageSize: '768x512',
    promptModel: 'gpt-6-luna', imageQuality: 'preview', imageComplexity: 'none' };
  await page.route('**/api/v1/**', async route => {
    const path = new URL(route.request().url()).pathname;
    if (path.endsWith('/settings/provider')) {
      expect(route.request().postDataJSON()).toEqual({
        provider: 'OpenAICompatible', baseUrl: 'https://setup.example/v1',
        apiKey: 'local-browser-fixture',
      });
      settings = { ...settings, provider: 'OpenAICompatible', revision: 2 };
      await route.fulfill({ json: {
        ...settings, gateway: {
          baseUrl: 'https://setup.example/v1/', promptModels: ['gpt-6-luna'], imageModels: ['gpt-image-2.6-flare'],
        },
      } });
    } else if (path.endsWith('/settings')) {
      await route.fulfill({ json: settings });
    } else if (path.endsWith('/events')) {
      await route.fulfill({ contentType: 'text/event-stream', body: ': connected\n\n' });
    } else {
      await route.fulfill({ json: [] });
    }
  });
  await page.goto('/');
  await page.getByLabel(/Language|语言/, { exact: true }).selectOption('zh');
  await page.getByRole('button', { name: '引擎设置' }).click();
  await page.getByRole('button', { name: '配置服务商' }).click();
  await page.locator('select[name=provider]').selectOption('OpenAICompatible');
  await page.getByLabel('网关基础地址').fill('https://setup.example/v1');
  const save = page.getByRole('button', { name: '保存服务商' });
  await expect(save).toBeDisabled();
  const key = page.getByLabel('API 密钥', { exact: true });
  await expect(key).toHaveAttribute('type', 'password');
  await key.fill('local-browser-fixture');
  await save.click();
  await expect(page.getByText('https://setup.example/v1/')).toBeVisible();
  await page.getByRole('button', { name: '配置服务商' }).click();
  await expect(page.getByLabel('API 密钥', { exact: true })).toHaveValue('');
});
