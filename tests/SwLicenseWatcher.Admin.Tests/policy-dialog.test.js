const fs = require("node:fs");
const path = require("node:path");
const assert = require("node:assert/strict");
const { test } = require("node:test");

const source = fs.readFileSync(
  path.join(__dirname, "../../src/SwLicenseWatcher.Admin/wwwroot/js/policy-dialog.js"),
  "utf8");
const window = {};
new Function("window", source)(window);

test("opens a connected dialog and routes Escape through the close button", () => {
  let clicked = 0;
  let prevented = false;
  const dialog = {
    isConnected: true,
    open: false,
    showModal() { this.open = true; },
    close() { this.open = false; },
    querySelector(selector) {
      assert.equal(selector, "[data-policy-close]");
      return { click() { clicked++; } };
    },
  };

  window.swlwPolicyDialog.show(dialog);
  assert.equal(dialog.open, true);
  dialog.oncancel({ preventDefault() { prevented = true; } });
  assert.equal(prevented, true);
  assert.equal(clicked, 1);
  window.swlwPolicyDialog.close(dialog);
  assert.equal(dialog.open, false);
  window.swlwPolicyDialog.close(dialog);
});

test("does not open a detached or already open dialog", () => {
  let shown = 0;
  const dialog = { isConnected: false, open: false, showModal() { shown++; } };
  window.swlwPolicyDialog.show(dialog);
  dialog.isConnected = true;
  dialog.open = true;
  window.swlwPolicyDialog.show(dialog);
  assert.equal(shown, 0);
});
