window.swlwDownloadFromUrl = async function (url, fileName, token, idleMs, retryMs) {
  const parts = [];
  let received = 0;
  let expected = null;
  let failures = 0;
  const maxFailures = 4;
  // Signing runs before the first byte. This limit applies only between body chunks.
  const idle = Number.isFinite(idleMs) && idleMs > 0 ? idleMs : 60000;
  const retry = Number.isFinite(retryMs) && retryMs >= 0 ? retryMs : 400;

  while (failures < maxFailures) {
    let baseline = received;
    const headers = { "cache-control": "no-cache" };
    if (token) {
      headers.authorization = "Bearer " + token;
    }
    if (received > 0) {
      headers.range = "bytes=" + received + "-";
    }

    const controller = new AbortController();
    let response;
    try {
      response = await fetch(url, {
        method: "GET",
        headers,
        credentials: "include",
        cache: "no-store",
        signal: controller.signal
      });
    } catch (error) {
      failures += 1;
      if (failures >= maxFailures) {
        return "0\n";
      }
      await delay(retry * failures);
      continue;
    }

    if (response.status === 206) {
      const range = contentRange(response.headers.get("content-range"));
      if (!range || range.start !== received || range.total <= received) {
        await abandon(controller, response);
        failures += 1;
        if (failures >= maxFailures) {
          return "0\n";
        }
        await delay(retry * failures);
        continue;
      }
      expected = range.total;
    } else if (response.status === 200) {
      if (received > 0) {
        parts.length = 0;
        received = 0;
        expected = null;
        baseline = 0;
      }
      const length = contentLength(response.headers.get("content-length"));
      if (length === null) {
        await abandon(controller, response);
        failures += 1;
        if (failures >= maxFailures) {
          return "0\n";
        }
        await delay(retry * failures);
        continue;
      }
      expected = length;
    } else {
      const body = await readText(response);
      await abandon(controller, response);
      if ((response.status >= 400 && response.status < 500) || received === 0) {
        return response.status + "\n" + body;
      }
      failures += 1;
      if (failures >= maxFailures) {
        return response.status + "\n" + body;
      }
      await delay(retry * failures);
      continue;
    }

    try {
      received += await readChunks(response, parts, idle);
    } catch (error) {
      received += error && error.bytesRead ? error.bytesRead : 0;
      await abandon(controller, response);
      if (!(await noteProgress(received > baseline))) {
        return "0\n";
      }
      continue;
    }

    if (expected !== null && received === expected) {
      saveBlob(parts, response.headers.get("content-type"), fileName);
      return "ok";
    }

    if (!(await noteProgress(received > baseline))) {
      return "0\n";
    }
  }

  return "0\n";

  async function noteProgress(madeProgress) {
    if (madeProgress) {
      failures = 0;
    } else {
      failures += 1;
    }
    if (failures >= maxFailures) {
      return false;
    }
    await delay(retry * (failures === 0 ? 1 : failures));
    return true;
  }
};

function contentRange(header) {
  if (!header) {
    return null;
  }

  const marker = header.toLowerCase().indexOf("bytes");
  if (marker < 0) {
    return null;
  }

  let index = marker + "bytes".length;
  while (index < header.length && header[index] === " ") {
    index++;
  }

  const startAt = index;
  while (index < header.length && header[index] >= "0" && header[index] <= "9") {
    index++;
  }

  if (index === startAt || header[index] !== "-") {
    return null;
  }

  const start = Number(header.slice(startAt, index));
  const slash = header.lastIndexOf("/");
  if (slash < 0 || !Number.isInteger(start) || start < 0) {
    return null;
  }

  const totalText = header.slice(slash + 1).trim();
  const total = Number(totalText);
  if (totalText === "*" || !Number.isInteger(total) || total < 0) {
    return null;
  }

  return { start: start, total: total };
}

function contentLength(header) {
  if (!header) {
    return null;
  }

  const length = Number(header.trim());
  if (!Number.isInteger(length) || length < 0) {
    return null;
  }

  return length;
}

async function readChunks(response, parts, idleMs) {
  const reader = response.body && response.body.getReader ? response.body.getReader() : null;
  if (!reader) {
    const buffer = new Uint8Array(await withIdle(response.arrayBuffer(), idleMs));
    if (buffer.byteLength) {
      parts.push(buffer);
    }
    return buffer.byteLength;
  }

  let count = 0;
  try {
    while (true) {
      const step = await withIdle(reader.read(), idleMs);
      if (step.done) {
        return count;
      }

      parts.push(step.value);
      count += step.value.byteLength;
    }
  } catch (error) {
    error.bytesRead = count;
    throw error;
  }
}

function withIdle(promise, idleMs) {
  let timer;
  const timeout = new Promise(function (_, reject) {
    timer = setTimeout(function () {
      const error = new Error("stalled");
      error.stalled = true;
      reject(error);
    }, idleMs);
  });
  const work = Promise.resolve(promise).then(function (value) {
    clearTimeout(timer);
    return value;
  }, function (error) {
    clearTimeout(timer);
    throw error;
  });
  work.catch(function () {
    /* A read can reject after the idle timeout already won. */
  });
  return Promise.race([work, timeout]);
}

async function readText(response) {
  try {
    return await response.text();
  } catch (error) {
    return "";
  }
}

async function abandon(controller, response) {
  try {
    controller.abort();
  } catch (error) {
    /* already aborted */
  }
  await cancelBody(response);
}

async function cancelBody(response) {
  try {
    await response.body?.cancel();
  } catch (error) {
    /* already closed */
  }
}

function saveBlob(parts, contentType, fileName) {
  const blob = new Blob(parts, { type: contentType || "application/octet-stream" });
  const objectUrl = URL.createObjectURL(blob);
  const anchor = document.createElement("a");
  anchor.href = objectUrl;
  anchor.download = fileName || "download";
  document.body.appendChild(anchor);
  anchor.click();
  anchor.remove();
  const revoke = function () {
    URL.revokeObjectURL(objectUrl);
  };
  window.setTimeout(revoke, 300000);
  window.addEventListener("pagehide", revoke, { once: true });
}

function delay(ms) {
  return new Promise(function (resolve) {
    window.setTimeout(resolve, ms);
  });
}
