export interface Env {
  GUARD_KV: KVNamespace;
  MSA_CLIENT_ID?: string;
  MSA_TENANT?: string;
  ALLOWED_MSA_EMAILS?: string;
  SESSION_SECRET?: string;
  AGENT_API_TOKEN?: string;
  CF_ACCESS_TEAM_DOMAIN?: string;
  CF_ACCESS_AUD?: string;
}

export interface AuthSession {
  email: string;
  name: string;
  exp: number;
}

interface JwkKey {
  kid: string;
  kty: string;
  n?: string;
  e?: string;
  alg?: string;
  use?: string;
}

let cachedJwks: { keys: JwkKey[]; fetchedAt: number } | null = null;

function base64UrlToBytes(b64url: string): Uint8Array {
  const pad = "=".repeat((4 - (b64url.length % 4)) % 4);
  const b64 = (b64url + pad).replace(/-/g, "+").replace(/_/g, "/");
  const bin = atob(b64);
  const bytes = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
  return bytes;
}

function bytesToBase64Url(bytes: Uint8Array): string {
  let bin = "";
  for (let i = 0; i < bytes.length; i++) bin += String.fromCharCode(bytes[i]);
  return btoa(bin).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/g, "");
}

function decodeJwtPart<T>(part: string): T {
  const bytes = base64UrlToBytes(part);
  return JSON.parse(new TextDecoder().decode(bytes)) as T;
}

export function isAllowedEmail(email: string, allowlistRaw?: string): boolean {
  if (!email || !allowlistRaw) return false;
  const normalized = email.trim().toLowerCase();
  const allowed = allowlistRaw
    .split(/[,;\s]+/)
    .map((s) => s.trim().toLowerCase())
    .filter(Boolean);
  return allowed.includes(normalized);
}

export async function verifyMicrosoftIdToken(
  idToken: string,
  expectedClientId: string,
  expectedNonce?: string,
  customJwksFetcher?: () => Promise<{ keys: JwkKey[] }>
): Promise<{ email: string; name: string }> {
  const parts = idToken.split(".");
  if (parts.length !== 3) throw new Error("无效的 JWT 格式");

  const header = decodeJwtPart<{ alg: string; kid: string }>(parts[0]);
  if (header.alg !== "RS256" || !header.kid) {
    throw new Error("不支持的令牌签名算法");
  }

  const payload = decodeJwtPart<{
    aud?: string;
    iss?: string;
    tid?: string;
    exp?: number;
    nbf?: number;
    nonce?: string;
    email?: string;
    preferred_username?: string;
    name?: string;
  }>(parts[1]);

  const nowSec = Math.floor(Date.now() / 1000);
  if (!payload.aud || payload.aud.toLowerCase() !== expectedClientId.trim().toLowerCase()) {
    throw new Error("令牌 Client ID (aud) 不匹配");
  }
  const validIssuer =
    (payload.tid && payload.iss === `https://login.microsoftonline.com/${payload.tid}/v2.0`) ||
    payload.iss === "https://login.live.com" ||
    payload.iss === "https://login.live.com/";
  if (!validIssuer) {
    throw new Error("无效的 Microsoft 签发者 (iss)");
  }
  if (!payload.exp || payload.exp < nowSec - 30) {
    throw new Error("登录令牌已过期");
  }
  if (payload.nbf && payload.nbf > nowSec + 120) {
    throw new Error("登录令牌尚未生效");
  }
  if (expectedNonce && payload.nonce !== expectedNonce) {
    throw new Error("Nonce 校验失败");
  }

  let jwks: { keys: JwkKey[] };
  if (customJwksFetcher) {
    jwks = await customJwksFetcher();
  } else {
    if (!cachedJwks || Date.now() - cachedJwks.fetchedAt > 3600_000) {
      const resp = await fetch("https://login.microsoftonline.com/consumers/discovery/v2.0/keys");
      if (!resp.ok) throw new Error("无法获取 Microsoft 公钥列表");
      const data = (await resp.json()) as { keys: JwkKey[] };
      cachedJwks = { keys: data.keys || [], fetchedAt: Date.now() };
    }
    jwks = { keys: cachedJwks.keys };
  }

  const jwk = jwks.keys.find((k) => k.kid === header.kid && k.kty === "RSA");
  if (!jwk || !jwk.n || !jwk.e) throw new Error("未找到匹配的 Microsoft 签名公钥");

  const cryptoKey = await crypto.subtle.importKey(
    "jwk",
    { kty: "RSA", n: jwk.n, e: jwk.e, alg: "RS256", ext: true },
    { name: "RSASSA-PKCS1-v1_5", hash: "SHA-256" },
    false,
    ["verify"]
  );

  const signedData = new TextEncoder().encode(`${parts[0]}.${parts[1]}`);
  const signature = base64UrlToBytes(parts[2]);
  const valid = await crypto.subtle.verify("RSASSA-PKCS1-v1_5", cryptoKey, signature, signedData);
  if (!valid) throw new Error("Microsoft 令牌数字签名验证未通过");

  const email = (payload.email || payload.preferred_username || "").trim().toLowerCase();
  if (!email) throw new Error("Microsoft 账户未返回邮箱标识");

  return {
    email,
    name: payload.name || email
  };
}

async function getHmacKey(secret: string): Promise<CryptoKey> {
  return crypto.subtle.importKey(
    "raw",
    new TextEncoder().encode(secret),
    { name: "HMAC", hash: "SHA-256" },
    false,
    ["sign", "verify"]
  );
}

export async function signSessionCookie(session: AuthSession, secret: string): Promise<string> {
  const payloadB64 = bytesToBase64Url(new TextEncoder().encode(JSON.stringify(session)));
  const key = await getHmacKey(secret);
  const sig = await crypto.subtle.sign("HMAC", key, new TextEncoder().encode(payloadB64));
  return `${payloadB64}.${bytesToBase64Url(new Uint8Array(sig))}`;
}

export async function verifySessionCookie(token: string, secret: string): Promise<AuthSession | null> {
  if (!token || !secret) return null;
  const idx = token.indexOf(".");
  if (idx <= 0) return null;
  const payloadB64 = token.slice(0, idx);
  const sigB64 = token.slice(idx + 1);
  try {
    const key = await getHmacKey(secret);
    const valid = await crypto.subtle.verify(
      "HMAC",
      key,
      base64UrlToBytes(sigB64),
      new TextEncoder().encode(payloadB64)
    );
    if (!valid) return null;
    const session = decodeJwtPart<AuthSession>(payloadB64);
    if (!session.exp || session.exp < Math.floor(Date.now() / 1000)) return null;
    return session;
  } catch {
    return null;
  }
}

export function parseCookies(cookieHeader: string | null): Record<string, string> {
  const out: Record<string, string> = {};
  if (!cookieHeader) return out;
  for (const pair of cookieHeader.split(";")) {
    const eq = pair.indexOf("=");
    if (eq > 0) {
      out[pair.slice(0, eq).trim()] = decodeURIComponent(pair.slice(eq + 1).trim());
    }
  }
  return out;
}

export async function verifyCloudflareAccessJwt(req: Request, env: Env): Promise<AuthSession | null> {
  if (!env.CF_ACCESS_TEAM_DOMAIN || !env.CF_ACCESS_AUD) return null;
  const assertion = req.headers.get("Cf-Access-Jwt-Assertion");
  if (!assertion) return null;

  const parts = assertion.split(".");
  if (parts.length !== 3) return null;
  try {
    const header = decodeJwtPart<{ kid: string; alg: string }>(parts[0]);
    if (header.alg !== "RS256" || !header.kid) return null;
    const payload = decodeJwtPart<{ aud?: string | string[]; email?: string; exp?: number }>(parts[1]);
    const audList = Array.isArray(payload.aud) ? payload.aud : payload.aud ? [payload.aud] : [];
    if (!audList.includes(env.CF_ACCESS_AUD)) return null;
    if (!payload.exp || payload.exp < Math.floor(Date.now() / 1000)) return null;

    const domain = env.CF_ACCESS_TEAM_DOMAIN.replace(/^https?:\/\//, "").replace(/\/+$/, "");
    const certsResp = await fetch(`https://${domain}/cdn-cgi/access/certs`);
    if (!certsResp.ok) return null;
    const certs = (await certsResp.json()) as { keys: JwkKey[] };
    const jwk = (certs.keys || []).find((k) => k.kid === header.kid);
    if (!jwk) return null;

    const key = await crypto.subtle.importKey(
      "jwk",
      jwk as JsonWebKey,
      { name: "RSASSA-PKCS1-v1_5", hash: "SHA-256" },
      false,
      ["verify"]
    );
    const ok = await crypto.subtle.verify(
      "RSASSA-PKCS1-v1_5",
      key,
      base64UrlToBytes(parts[2]),
      new TextEncoder().encode(`${parts[0]}.${parts[1]}`)
    );
    if (!ok || !payload.email) return null;
    if (env.ALLOWED_MSA_EMAILS && !isAllowedEmail(payload.email, env.ALLOWED_MSA_EMAILS)) return null;
    return { email: payload.email.toLowerCase(), name: payload.email, exp: payload.exp };
  } catch {
    return null;
  }
}

export async function getAuthenticatedAdmin(req: Request, env: Env): Promise<AuthSession | null> {
  if (env.SESSION_SECRET) {
    const cookies = parseCookies(req.headers.get("Cookie"));
    const token = cookies["ts_msa_session"];
    if (token) {
      const sess = await verifySessionCookie(token, env.SESSION_SECRET);
      if (sess && isAllowedEmail(sess.email, env.ALLOWED_MSA_EMAILS)) {
        return sess;
      }
    }
  }
  return verifyCloudflareAccessJwt(req, env);
}
