const defaultLimit = 64 * 1024;

export function createSseParser(onEvent, { onRetry = () => {}, limit = defaultLimit } = {}) {
  const decoder = new TextDecoder("utf-8", { fatal: true, ignoreBOM: true });
  const lineParts = [];
  let byteCount = 0;
  let afterCr = false;
  let firstLine = true;
  let event = "";
  let lastEventId = "";
  let data = [];

  function addBytes(count) {
    byteCount += count;
    if (byteCount > limit) {
      throw new RangeError("The SSE event exceeded the buffer limit.");
    }
  }

  function readLine() {
    lineParts.push(decoder.decode());
    let line = lineParts.join("");
    lineParts.length = 0;
    if (firstLine) {
      firstLine = false;
      if (line.startsWith("\ufeff")) line = line.slice(1);
    }
    if (line === "") {
      if (data.length !== 0) {
        onEvent({ event: event || "message", id: lastEventId, data: data.join("\n") });
      }
      event = "";
      data = [];
      byteCount = 0;
      return;
    }
    if (line.startsWith(":")) return;

    const colon = line.indexOf(":");
    const field = colon < 0 ? line : line.slice(0, colon);
    let value = colon < 0 ? "" : line.slice(colon + 1);
    if (value.startsWith(" ")) value = value.slice(1);
    switch (field) {
      case "event":
        event = value;
        break;
      case "data":
        data.push(value);
        break;
      case "id":
        if (!value.includes("\0")) lastEventId = value;
        break;
      case "retry": {
        if (/^[0-9]+$/.test(value) && Number.isSafeInteger(Number(value))) {
          onRetry(Number(value));
        }
        break;
      }
    }
  }

  function readFragment(fragment) {
    if (fragment.length === 0) return;
    addBytes(fragment.length);
    const decoded = decoder.decode(fragment, { stream: true });
    if (decoded) lineParts.push(decoded);
  }

  return {
    push(chunk) {
      let start = 0;
      for (let index = 0; index < chunk.length; index++) {
        const byte = chunk[index];
        if (afterCr) {
          afterCr = false;
          if (byte === 10) {
            if (byteCount !== 0) addBytes(1);
            start = index + 1;
            continue;
          }
        }
        if (byte !== 10 && byte !== 13) continue;

        readFragment(chunk.subarray(start, index));
        addBytes(1);
        readLine();
        start = index + 1;
        afterCr = byte === 13;
      }
      readFragment(chunk.subarray(start));
    }
  };
}
