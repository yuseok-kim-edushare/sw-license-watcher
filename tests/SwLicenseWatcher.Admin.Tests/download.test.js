const fs = require("node:fs");
const path = require("node:path");
const assert = require("node:assert/strict");
const { test } = require("node:test");

const source = fs.readFileSync(
  path.join(__dirname, "../../src/SwLicenseWatcher.Admin/wwwroot/js/download.js"),
  "utf8");

function load(env) {
  const wrapped = `
    const window = env.window;
    const document = env.document;
    const URL = env.URL;
    const fetch = (url, options) => env.fetch(url, options);
    ${source}
    return window.swlwDownloadFromUrl;
  `;
  return new Function("env", wrapped)(env);
}

function harness(steps) {
  const calls = [];
  const saved = [];
  let index = 0;
  const env = {
    window: {
      setTimeout(fn, ms, ...args) {
        const timer = setTimeout(fn, ms, ...args);
        // The blob URL is revoked after five minutes. Leave that timer unref'd so the
        // process can exit, but keep retry delays referenced. Node's test runner cancels
        // a test whose promise is waiting on an unref'd timer.
        if (ms >= 1000) {
          timer.unref?.();
        }
        return timer;
      },
      addEventListener() {},
    },
    document: {
      body: { appendChild() {} },
      createElement() {
        return { click() {}, remove() {} };
      },
    },
    URL: {
      createObjectURL(blob) {
        saved.push(blob);
        return "blob:swlw";
      },
      revokeObjectURL() {},
    },
    fetch(url, options) {
      calls.push({
        range: options.headers && options.headers.range ? options.headers.range : null,
        authorization: options.headers && options.headers.authorization ? options.headers.authorization : null,
      });
      const step = steps[Math.min(index, steps.length - 1)];
      index += 1;
      if (step.networkError) {
        return Promise.reject(new Error("offline"));
      }
      return Promise.resolve(fakeResponse(step));
    },
  };
  return { download: load(env), calls, saved };
}

function fakeResponse(step) {
  const headers = {};
  for (const [key, value] of Object.entries(step.headers || {})) {
    headers[key.toLowerCase()] = value;
  }
  const chunks = step.chunks || [];
  return {
    status: step.status,
    ok: step.status >= 200 && step.status < 300,
    headers: {
      get(name) {
        return Object.prototype.hasOwnProperty.call(headers, name.toLowerCase())
          ? headers[name.toLowerCase()]
          : null;
      },
    },
    text() {
      return Promise.resolve(step.text || "");
    },
    body: {
      getReader() {
        let cursor = 0;
        return {
          read() {
            if (cursor >= chunks.length) {
              return Promise.resolve({ done: true, value: undefined });
            }
            const chunk = chunks[cursor];
            cursor += 1;
            if (chunk === "stall") {
              return new Promise(function () {});
            }
            return Promise.resolve({ done: false, value: chunk });
          },
        };
      },
      cancel() {
        return Promise.resolve();
      },
    },
  };
}

function byte(value) {
  return new Uint8Array([value]);
}

async function savedBytes(saved) {
  assert.equal(saved.length, 1);
  return Buffer.from(await saved[0].arrayBuffer());
}

function download(session) {
  return session.download("https://license.example/setup", "Setup.exe", "secret", 40, 0);
}

test("saves a complete response and sends the bearer token", async () => {
  const session = harness([
    {
      status: 200,
      headers: { "content-length": "3", "content-type": "application/octet-stream" },
      chunks: [new Uint8Array([1, 2, 3])],
    },
  ]);

  assert.equal(await download(session), "ok");
  assert.deepEqual(await savedBytes(session.saved), Buffer.from([1, 2, 3]));
  assert.equal(session.calls[0].authorization, "Bearer secret");
  assert.equal(session.calls[0].range, null);
});

test("resumes past four attempts when each attempt adds bytes", async () => {
  const steps = [
    {
      status: 200,
      headers: { "content-length": "6", "content-type": "application/octet-stream" },
      chunks: [byte(1)],
    },
  ];
  for (let start = 1; start < 6; start += 1) {
    steps.push({
      status: 206,
      headers: { "content-range": "bytes " + start + "-" + start + "/6" },
      chunks: [byte(start + 1)],
    });
  }
  const session = harness(steps);

  assert.equal(await download(session), "ok");
  assert.deepEqual(await savedBytes(session.saved), Buffer.from([1, 2, 3, 4, 5, 6]));
  assert.equal(session.calls.length, 6);
  assert.equal(session.calls[1].range, "bytes=1-");
  assert.equal(session.calls[5].range, "bytes=5-");
});

test("does not append a partial response that starts at the wrong offset", async () => {
  const bad = {
    status: 206,
    headers: { "content-range": "bytes 0-1/4" },
    chunks: [new Uint8Array([9, 9])],
  };
  const session = harness([
    {
      status: 200,
      headers: { "content-length": "4" },
      chunks: [new Uint8Array([1, 2])],
    },
    bad,
    bad,
    bad,
    bad,
  ]);

  assert.equal(await download(session), "0\n");
  assert.equal(session.saved.length, 0);
  assert.equal(session.calls.length, 5);
});

test("does not finish a resume whose total length is unknown", async () => {
  const unknown = {
    status: 206,
    headers: { "content-range": "bytes 1-1/*", "content-length": "1" },
    chunks: [byte(2)],
  };
  const session = harness([
    {
      status: 200,
      headers: { "content-length": "4" },
      chunks: [byte(1)],
    },
    unknown,
    unknown,
    unknown,
    unknown,
  ]);

  assert.equal(await download(session), "0\n");
  assert.equal(session.saved.length, 0);
});

test("does not save a body longer than the declared length", async () => {
  const session = harness([
    {
      status: 200,
      headers: { "content-length": "2" },
      chunks: [new Uint8Array([1, 2, 3])],
    },
    { status: 416, text: "range" },
  ]);

  assert.equal(await download(session), "416\nrange");
  assert.equal(session.saved.length, 0);
  assert.equal(session.calls[1].range, "bytes=3-");
});

test("resumes after the body goes quiet", async () => {
  const session = harness([
    {
      status: 200,
      headers: { "content-length": "2", "content-type": "application/octet-stream" },
      chunks: [byte(4), "stall"],
    },
    {
      status: 206,
      headers: { "content-range": "bytes 1-1/2", "content-type": "application/octet-stream" },
      chunks: [byte(5)],
    },
  ]);
  const started = Date.now();

  assert.equal(await download(session), "ok");
  assert.deepEqual(await savedBytes(session.saved), Buffer.from([4, 5]));
  assert.equal(session.calls[1].range, "bytes=1-");
  assert.ok(Date.now() - started < 1000);
});

test("returns unauthorized and server errors that happen before any bytes", async () => {
  const unauthorized = harness([{ status: 401, text: "{}" }]);
  assert.equal(await download(unauthorized), "401\n{}");
  assert.equal(unauthorized.calls.length, 1);

  const failed = harness([{ status: 500, text: "nope" }]);
  assert.equal(await download(failed), "500\nnope");
  assert.equal(failed.calls.length, 1);
});

test("gives up after four connection failures", async () => {
  const session = harness([{ networkError: true }]);

  assert.equal(await download(session), "0\n");
  assert.equal(session.calls.length, 4);
});
