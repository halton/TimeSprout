import test from "node:test";
import assert from "node:assert/strict";

// In-memory mock KVNamespace for testing Worker end-to-end
class MemoryKV {
  store = new Map();
  async get(key) {
    return this.store.has(key) ? this.store.get(key) : null;
  }
  async put(key, value) {
    this.store.set(key, String(value));
  }
  async delete(key) {
    this.store.delete(key);
  }
}

function b64UrlEncodeBytes(bytes) {
  return Buffer.from(bytes)
    .toString("base64")
    .replace(/\+/g, "-")
    .replace(/\//g, "_")
    .replace(/=+$/g, "");
}

function b64UrlEncodeJson(obj) {
  return b64UrlEncodeBytes(Buffer.from(JSON.stringify(obj), "utf8"));
}

async function createSignedMockMsaToken(privateKey, kid, claims) {
  const headerB64 = b64UrlEncodeJson({ alg: "RS256", typ: "JWT", kid });
  const payloadB64 = b64UrlEncodeJson(claims);
  const signingInput = new TextEncoder().encode(`${headerB64}.${payloadB64}`);
  const sig = await crypto.subtle.sign("RSASSA-PKCS1-v1_5", privateKey, signingInput);
  return `${headerB64}.${payloadB64}.${b64UrlEncodeBytes(new Uint8Array(sig))}`;
}

test("Cloud Worker enforces MSA RS256 OAuth allowlist, syncs Windows Agent, and delivers remote commands", async () => {
  // Dynamically transpile TypeScript Worker modules with TypeScript compiler API (zero build step needed)
  const ts = await import("typescript");
  const fs = await import("node:fs");
  const path = await import("node:path");
  const os = await import("node:os");
  const { pathToFileURL } = await import("node:url");

  const tmpDir = fs.mkdtempSync(path.join(os.tmpdir(), "atg-worker-test-"));
  for (const file of ["auth.ts", "ui.ts", "index.ts"]) {
    const src = fs.readFileSync(path.join(process.cwd(), "src", file), "utf8");
    let js = ts.transpileModule(src, {
      compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.ES2022 }
    }).outputText;
    js = js.replace(/from "\.\/(auth|ui)"/g, 'from "./$1.mjs"');
    fs.writeFileSync(path.join(tmpDir, file.replace(/\.ts$/, ".mjs")), js, "utf8");
  }

  const workerMod = await import(pathToFileURL(path.join(tmpDir, "index.mjs")).href);
  const worker = workerMod.default;

  // Generate ephemeral RSA-2048 keypair simulating Microsoft OIDC JWKS
  const keyPair = await crypto.subtle.generateKey(
    {
      name: "RSASSA-PKCS1-v1_5",
      modulusLength: 2048,
      publicExponent: new Uint8Array([1, 0, 1]),
      hash: "SHA-256"
    },
    true,
    ["sign", "verify"]
  );
  const publicJwk = await crypto.subtle.exportKey("jwk", keyPair.publicKey);
  const kid = "msa-test-key-1";
  const jwksFetcher = async () => ({
    keys: [{ ...publicJwk, kid, kty: "RSA", alg: "RS256", use: "sig" }]
  });

  const env = {
    GUARD_KV: new MemoryKV(),
    MSA_CLIENT_ID: "11111111-2222-3333-4444-555555555555",
    MSA_TENANT: "common",
    ALLOWED_MSA_EMAILS: "owner@example.com",
    SESSION_SECRET: "super-secret-hmac-session-key-for-tests",
    AGENT_API_TOKEN: "agent-secret-token-xyz"
  };

  // 1. Unauthenticated /api/admin/state must return 401
  const unauthResp = await worker.fetch(new Request("https://sprout.ciyuanllm.net/api/admin/state"), env);
  assert.equal(unauthResp.status, 401);

  // 2. Non-allowlisted MSA user must be rejected with 403
  const nowSec = Math.floor(Date.now() / 1000);
  const intruderJwt = await createSignedMockMsaToken(keyPair.privateKey, kid, {
    aud: env.MSA_CLIENT_ID,
    tid: "9188040d-6c67-4c5b-b112-36a304b66dad",
    iss: "https://login.microsoftonline.com/9188040d-6c67-4c5b-b112-36a304b66dad/v2.0",
    exp: nowSec + 3600,
    nonce: "n1",
    email: "stranger@example.com"
  });
  const intruderResp = await worker.fetch(
    new Request("https://sprout.ciyuanllm.net/api/auth/session", {
      method: "POST",
      body: JSON.stringify({ idToken: intruderJwt, nonce: "n1" })
    }),
    env,
    undefined,
    jwksFetcher
  );
  assert.equal(intruderResp.status, 403);

  // 3. Authorized MSA owner signs in -> receives signed HttpOnly session cookie
  const ownerJwt = await createSignedMockMsaToken(keyPair.privateKey, kid, {
    aud: env.MSA_CLIENT_ID,
    tid: "9188040d-6c67-4c5b-b112-36a304b66dad",
    iss: "https://login.microsoftonline.com/9188040d-6c67-4c5b-b112-36a304b66dad/v2.0",
    exp: nowSec + 3600,
    nonce: "n2",
    email: "owner@example.com",
    name: "Owner"
  });
  const loginResp = await worker.fetch(
    new Request("https://sprout.ciyuanllm.net/api/auth/session", {
      method: "POST",
      body: JSON.stringify({ idToken: ownerJwt, nonce: "n2" })
    }),
    env,
    undefined,
    jwksFetcher
  );
  assert.equal(loginResp.status, 200);
  const setCookie = loginResp.headers.get("Set-Cookie") || "";
  assert.match(setCookie, /ts_msa_session=/);
  const cookieHeader = setCookie.split(";")[0];

  // 4. Windows Agent syncs initial policy & status
  const sync1 = await worker.fetch(
    new Request("https://sprout.ciyuanllm.net/api/agent/sync", {
      method: "POST",
      headers: { Authorization: `Bearer ${env.AGENT_API_TOKEN}` },
      body: JSON.stringify({
        deviceId: "testpc",
        hostname: "TESTPC",
        localDate: "2026-12-13",
        knownPolicyVersion: 0,
        initialPolicy: {
          version: 1,
          updatedAt: new Date().toISOString(),
          enabled: true,
          targetUsers: ["S-1-5-21-TEST-1004"],
          rules: [
            {
              appName: "DemoApp",
              processName: "demo.exe",
              enabled: true,
              weekdaySchedule: "18:00-20:00",
              weekendSchedule: "09:00-20:00",
              dailyLimitMinutes: 60
            }
          ]
        }
      })
    }),
    env
  );
  assert.equal(sync1.status, 200);

  // 5. MSA Admin grants +15 min bonus and queues a remote command
  const bonusResp = await worker.fetch(
    new Request("https://sprout.ciyuanllm.net/api/admin/bonus?deviceId=testpc", {
      method: "POST",
      headers: { Cookie: cookieHeader },
      body: JSON.stringify({ processName: "demo.exe", minutes: 15 })
    }),
    env
  );
  assert.equal(bonusResp.status, 200);

  const cmdResp = await worker.fetch(
    new Request("https://sprout.ciyuanllm.net/api/admin/command?deviceId=testpc", {
      method: "POST",
      headers: { Cookie: cookieHeader },
      body: JSON.stringify({ type: "kill_process", payload: { processName: "demo.exe" } })
    }),
    env
  );
  assert.equal(cmdResp.status, 200);

  // 6. Next Agent sync receives updated policy (version=2, bonusMinutesToday=15) & pending command
  const sync2 = await worker.fetch(
    new Request("https://sprout.ciyuanllm.net/api/agent/sync", {
      method: "POST",
      headers: { Authorization: `Bearer ${env.AGENT_API_TOKEN}` },
      body: JSON.stringify({
        deviceId: "testpc",
        knownPolicyVersion: 1
      })
    }),
    env
  );
  const sync2Json = await sync2.json();
  assert.equal(sync2Json.policyUpdated, true);
  assert.equal(sync2Json.policy.version, 2);
  assert.equal(sync2Json.policy.rules[0].bonusMinutesToday, 15);
  assert.equal(sync2Json.commands.length, 1);
  assert.equal(sync2Json.commands[0].type, "kill_process");

  // 7. MSA Admin requests on-demand screenshot -> Agent uploads -> only MSA Admin can view
  const reqShot = await worker.fetch(
    new Request("https://sprout.ciyuanllm.net/api/admin/request-screenshot?deviceId=testpc", {
      method: "POST",
      headers: { Cookie: cookieHeader }
    }),
    env
  );
  assert.equal(reqShot.status, 200);

  const uploadShot = await worker.fetch(
    new Request("https://sprout.ciyuanllm.net/api/agent/screenshot", {
      method: "POST",
      headers: { Authorization: `Bearer ${env.AGENT_API_TOKEN}` },
      body: JSON.stringify({
        ok: true,
        deviceId: "testpc",
        capturedAtUtc: new Date().toISOString(),
        localTime: "2026-12-13 14:25:00",
        userName: "KidUser",
        width: 1600,
        height: 1000,
        statusMessage: "已截取受监管账户当前屏幕",
        imageDataUrl: "data:image/jpeg;base64,/9j/4AAQSkZJRg=="
      })
    }),
    env
  );
  assert.equal(uploadShot.status, 200);

  const unauthGetShot = await worker.fetch(
    new Request("https://sprout.ciyuanllm.net/api/admin/screenshot?deviceId=testpc"),
    env
  );
  assert.equal(unauthGetShot.status, 401);

  const authGetShot = await worker.fetch(
    new Request("https://sprout.ciyuanllm.net/api/admin/screenshot?deviceId=testpc", {
      headers: { Cookie: cookieHeader }
    }),
    env
  );
  assert.equal(authGetShot.status, 200);
  const shotData = await authGetShot.json();
  assert.equal(shotData.screenshot.ok, true);
  assert.equal(shotData.screenshot.width, 1600);
  assert.match(shotData.screenshot.imageDataUrl, /^data:image\/jpeg;base64,/);

  fs.rmSync(tmpDir, { recursive: true, force: true });
});
