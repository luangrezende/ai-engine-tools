---
name: playwright-e2e
description: "Playwright - E2E, stable selectors, authentication, API mocks, visual regression, accessibility with axe and API tests. Use when writing or debugging a Playwright test."
---

# playwright-e2e

Essentials:
- getByRole/getByLabel; no brittle CSS selectors or waitForTimeout.
- Saved login state (storageState) per role; data isolated per test.
- Visual: toHaveScreenshot with masks for dynamic content.
- Accessibility: @axe-core/playwright on the main flows.
- Run with trace on-first-retry to debug failures.

Validation: the test passes 3 times in a row locally.
