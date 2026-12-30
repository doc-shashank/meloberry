import test from "node:test";
import assert from "node:assert/strict";

// Mock window.chrome.webview BEFORE importing rpc.js so MeloberryRpcClient binds to it.
const inboundListeners = [];
const postedMessages = [];

globalThis.window = {
  chrome: {
    webview: {
      addEventListener(type, fn) {
        if (type === "message") inboundListeners.push(fn);
      },
      postMessage(payload) {
        postedMessages.push(payload);
      }
    }
  }
};

function emitInbound(data) {
  for (const fn of inboundListeners) fn({ data });
}

const { rpc } = await import("../../../src/apps/Meloberry.Gui/WebAssets/js/core/rpc.js");

test("rpc.call correlates request id and resolves response result", async () => {
  postedMessages.length = 0;
  const promise = rpc.call("session.list", { filter: "all" });
  assert.equal(postedMessages.length, 1);

  const sent = postedMessages[0];
  assert.equal(sent.method, "session.list");
  assert.deepEqual(sent.params, { filter: "all" });

  emitInbound({ id: sent.id, ok: true, data: { sessions: ["s1"] } });
  const result = await promise;
  assert.deepEqual(result, { sessions: ["s1"] });
});

test("rpc.call rejects with Rpc.Timeout and cleans up pending entry on timeout", async () => {
  postedMessages.length = 0;
  await assert.rejects(
    () => rpc.call("shell.ping", {}, { timeoutMs: 25 }),
    (err) => {
      assert.equal(err.code, "Rpc.Timeout");
      assert.match(err.message, /timed out/i);
      return true;
    }
  );
  assert.equal(rpc._pending.size, 0);
});

test("rpc.on dispatches server events and unsubscribe stops delivery", () => {
  const received = [];
  const off = rpc.on("pdf.progress", (payload) => received.push(payload));

  emitInbound({ type: "event", event: "pdf.progress", payload: { stage: "extract", pct: 50 } });
  assert.equal(received.length, 1);
  assert.equal(received[0].pct, 50);

  off();
  emitInbound({ type: "event", event: "pdf.progress", payload: { stage: "extract", pct: 100 } });
  assert.equal(received.length, 1);
});
