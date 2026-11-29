import { defineConfig } from '@playwright/test';

// Die Bilder zeigen immer einen Vormittag (Gruss "Good morning", Uhr um 10): eine Zeitzone, in der es jetzt etwa 10 Uhr ist
let offset = 10 - new Date().getUTCHours();
if (offset > 14) offset -= 24;
if (offset < -12) offset += 24;
const timezoneId = offset === 0 ? 'Etc/GMT' : `Etc/GMT${offset > 0 ? '-' : '+'}${Math.abs(offset)}`;

// Nur fuer die README-Bilder (deploy/dev/screenshots.sh): eine Datei, die die normale Konfiguration nicht findet (kein *.spec.mjs).
export default defineConfig({
  testDir: '.',
  testMatch: 'screenshots.mjs',
  outputDir: '/out/results',
  workers: 1,
  retries: 0,
  timeout: 300_000,
  expect: { timeout: 30_000 },
  reporter: [['list']],
  use: {
    baseURL: 'http://127.0.0.1:8080',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    actionTimeout: 15_000,
    locale: 'en-GB',
    timezoneId,
  },
});
