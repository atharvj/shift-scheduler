import { defineConfig, devices } from '@playwright/test';
import { dirname, join, resolve } from 'node:path';
import { tmpdir } from 'node:os';

const port = Number(process.env['SHIFT_SCHEDULER_E2E_PORT'] ?? '5096');
const baseURL = `http://127.0.0.1:${port}`;
const api = resolve('../Api/bin/Release/net10.0/ShiftScheduler.Api.dll');
const webroot = resolve('dist/shift-scheduler-web/browser');

export default defineConfig({
  testDir: './e2e',
  timeout: 35_000,
  expect: { timeout: 8_000 },
  workers: 1,
  reporter: 'list',
  use: {
    ...devices['Desktop Chrome'],
    baseURL,
    viewport: { width: 1440, height: 1024 },
    timezoneId: 'America/Chicago',
    trace: 'retain-on-failure',
    video: process.env['SHIFT_SCHEDULER_DEMO_VIDEO'] ? { mode: 'on', size: { width: 1440, height: 1024 } } : 'off',
  },
  webServer: {
    command: `dotnet "${api}" --urls ${baseURL} --webroot "${webroot}"`,
    cwd: dirname(api),
    url: baseURL,
    timeout: 30_000,
    reuseExistingServer: false,
    env: {
      ASPNETCORE_ENVIRONMENT: 'Development',
      DOTNET_ENVIRONMENT: 'Development',
      Authentication__EnableDevelopmentHeader: 'false',
      Demo__EnableGuest: 'true',
      Database__Provider: 'Sqlite',
      Database__AutoMigrate: 'true',
      ConnectionStrings__Scheduling: `Data Source=${join(tmpdir(), `shift-scheduler-e2e-${process.pid}.db`)}`,
    },
  },
});
