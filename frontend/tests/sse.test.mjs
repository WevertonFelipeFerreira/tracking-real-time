import { deepEqual, equal, throws } from "node:assert/strict";
import test from "node:test";
import { createSseParser } from "../sse.js";

const encoder = new TextEncoder();

test("dispatches UTF-8 and mixed line endings across any chunk boundary", () => {
  const bytes = encoder.encode(
    "\ufeffretry: 3000\r\n\r\n: heartbeat\r\revent: tracking\nid: 2\r\ndata: posição\rdata: chegou!\r\r"
  );
  for (let position = 0; position <= bytes.length; position++) {
    const events = [];
    const retries = [];
    const parser = createSseParser(event => events.push(event), { onRetry: value => retries.push(value) });
    parser.push(bytes.subarray(0, position));
    parser.push(bytes.subarray(position));
    deepEqual(events, [{ event: "tracking", id: "2", data: "posição\nchegou!" }]);
    deepEqual(retries, [3000]);
  }
});

test("waits for a blank line and ignores heartbeat comments", () => {
  const events = [];
  const parser = createSseParser(event => events.push(event));
  parser.push(encoder.encode(": heartbeat\n\n"));
  parser.push(encoder.encode("event: tracking\ndata: payload\n"));
  equal(events.length, 0);
  parser.push(encoder.encode("\n"));
  deepEqual(events, [{ event: "tracking", id: "", data: "payload" }]);
});

test("retains a valid event ID and ignores unknown fields and invalid retry values", () => {
  const events = [];
  const retries = [];
  const parser = createSseParser(event => events.push(event), { onRetry: value => retries.push(value) });
  parser.push(encoder.encode("id: 3\nretry: -8\nretry: 1.5\nfield: value\ndata\n\n"));
  parser.push(encoder.encode("id: invalid\0id\nevent: custom\ndata:  another\n\n"));
  deepEqual(events, [
    { event: "message", id: "3", data: "" },
    { event: "custom", id: "3", data: " another" }
  ]);
  deepEqual(retries, []);
});

test("rejects invalid UTF-8 split across chunks", () => {
  const parser = createSseParser(() => {});
  parser.push(Uint8Array.of(0xe2));
  throws(() => parser.push(Uint8Array.of(0x0a)), TypeError);
});

test("bounds both a fragmented field and aggregate multiline data in bytes", () => {
  const unmatched = createSseParser(() => {});
  unmatched.push(encoder.encode("é".repeat(32768)));
  throws(() => unmatched.push(encoder.encode("x")), RangeError);

  const multiline = createSseParser(() => {});
  const line = encoder.encode(`data: ${"a".repeat(400)}\n`);
  for (let index = 0; index < 161; index++) {
    multiline.push(line);
  }
  throws(() => multiline.push(line), RangeError);
});

test("charges split CRLF bytes to the buffered event size", () => {
  const parser = createSseParser(() => {});
  parser.push(encoder.encode(":\r\n".repeat(21_844) + ":\r"));
  parser.push(encoder.encode("\n:"));
  throws(() => parser.push(encoder.encode("\r")), RangeError);
});
