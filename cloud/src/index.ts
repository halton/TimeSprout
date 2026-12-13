import {
  Env,
  getAuthenticatedAdmin,
  isAllowedEmail,
  signSessionCookie,
  verifyMicrosoftIdToken
} from "./auth";
import { renderWebConsoleHtml } from "./ui";

export interface AppRule {
  appName: string;
  processName: string;
  isGui?: boolean;
  enabled: boolean;
  weekdaySchedule: string;
  weekendSchedule: string;
  dailyLimitMinutes: number;
  bonusMinutesToday?: number;
  bonusDate?: string;
  allowUntilUtc?: string | null;
}

export interface PolicyConfig {
  version: number;
  updatedAt: string;
  enabled: boolean;
  targetUsers: string[];
  rules: AppRule[];
}

export interface RemoteCommand {
  id: string;
  type: string;
  payload: Record<string, string>;
  createdAt: string;
}

const BLOCKED_KEYWORDS = new Set(["禁止", "全天禁止", "禁用", "none", "off", "00:00-00:00"]);
const ALLDAY_KEYWORDS = new Set(["全天", "全天允许", "不限", "*", "all", "00:00-24:00", "0:00-24:00"]);

export function validateScheduleFormat(schedule: string): boolean {
  if (!schedule || !schedule.trim()) return true;
  const trimmed = schedule.trim();
  if (BLOCKED_KEYWORDS.has(trimmed.toLowerCase()) || ALLDAY_KEYWORDS.has(trimmed.toLowerCase())) {
    return true;
  }
  const norm = trimmed
    .replace(/[，；;]/g, ",")
    .replace(/：/g, ":")
    .replace(/[—–~至]/g, "-");

  for (const rawSeg of norm.split(",")) {
    const s = rawSeg.trim();
    if (!s) continue;
    const m = /^(\d{1,2}):(\d{2})-(\d{1,2}):(\d{2})$/.exec(s);
    if (!m) return false;
    const h1 = Number(m[1]), m1 = Number(m[2]);
    const h2 = Number(m[3]), m2 = Number(m[4]);
    const ok1 = (h1 >= 0 && h1 <= 23 && m1 >= 0 && m1 <= 59) || (h1 === 24 && m1 === 0);
    const ok2 = (h2 >= 0 && h2 <= 23 && m2 >= 0 && m2 <= 59) || (h2 === 24 && m2 === 0);
    if (!ok1 || !ok2) return false;
  }
  return true;
}

function jsonResp(status: number, data: unknown, extraHeaders?: Record<string, string>): Response {
  return new Response(JSON.stringify(data), {
    status,
    headers: {
      "Content-Type": "application/json; charset=utf-8",
      "Cache-Control": "no-store",
      ...(extraHeaders || {})
    }
  });
}

function timingSafeStringEqual(a: string, b: string): boolean {
  if (!a || !b || a.length !== b.length) return false;
  let diff = 0;
  for (let i = 0; i < a.length; i++) {
    diff |= a.charCodeAt(i) ^ b.charCodeAt(i);
  }
  return diff === 0;
}

function sanitizeDeviceId(raw: string | null | undefined): string {
  const cleaned = (raw || "default")
    .trim()
    .toLowerCase()
    .replace(/[^a-z0-9._-]/g, "");
  return cleaned || "default";
}

export default {
  async fetch(
    req: Request,
    env: Env,
    _ctx?: ExecutionContext,
    testJwksFetcher?: () => Promise<{ keys: Array<{ kid: string; kty: string; n?: string; e?: string }> }>
  ): Promise<Response> {
    const url = new URL(req.url);
    const path = url.pathname;
    const method = req.method.toUpperCase();

    // 1. Health endpoint
    if (path === "/api/health") {
      return jsonResp(200, { ok: true, service: "timesprout-cloud" });
    }

    // 2. MSA OAuth Session Exchange (POST /api/auth/session)
    if (path === "/api/auth/session" && method === "POST") {
      if (!env.MSA_CLIENT_ID || !env.SESSION_SECRET || !env.ALLOWED_MSA_EMAILS) {
        return jsonResp(500, {
          ok: false,
          error: "服务端尚未完成环境变量配置（需设置 MSA_CLIENT_ID、ALLOWED_MSA_EMAILS、SESSION_SECRET）"
        });
      }
      try {
        const body = (await req.json()) as { idToken?: string; nonce?: string };
        if (!body.idToken) return jsonResp(400, { ok: false, error: "缺少 idToken" });

        const identity = await verifyMicrosoftIdToken(
          body.idToken,
          env.MSA_CLIENT_ID,
          body.nonce,
          testJwksFetcher
        );

        if (!isAllowedEmail(identity.email, env.ALLOWED_MSA_EMAILS)) {
          return jsonResp(403, {
            ok: false,
            error: `拒绝访问：微软账户 ${identity.email} 不在授权管理员名单中`
          });
        }

        const exp = Math.floor(Date.now() / 1000) + 7 * 86400;
        const cookieVal = await signSessionCookie(
          { email: identity.email, name: identity.name, exp },
          env.SESSION_SECRET
        );

        return jsonResp(
          200,
          { ok: true, email: identity.email, name: identity.name },
          {
            "Set-Cookie": `ts_msa_session=${cookieVal}; Path=/; HttpOnly; Secure; SameSite=Lax; Max-Age=604800`
          }
        );
      } catch (err: unknown) {
        const msg = err instanceof Error ? err.message : "登录验证失败";
        return jsonResp(401, { ok: false, error: msg });
      }
    }

    if (path === "/api/auth/logout" && method === "POST") {
      return jsonResp(
        200,
        { ok: true },
        {
          "Set-Cookie": "ts_msa_session=; Path=/; HttpOnly; Secure; SameSite=Lax; Max-Age=0"
        }
      );
    }

    // 3. Windows Agent Sync Endpoint (POST /api/agent/sync)
    if (path === "/api/agent/sync" && method === "POST") {
      if (!env.AGENT_API_TOKEN) {
        return jsonResp(500, { ok: false, error: "AGENT_API_TOKEN not configured" });
      }
      const authHeader = req.headers.get("Authorization") || "";
      const token = authHeader.startsWith("Bearer ") ? authHeader.slice(7).trim() : "";
      if (!timingSafeStringEqual(token, env.AGENT_API_TOKEN.trim())) {
        return jsonResp(401, { ok: false, error: "Invalid agent token" });
      }

      const payload = (await req.json()) as {
        deviceId?: string;
        hostname?: string;
        agentVersion?: string;
        localTime?: string;
        localDate?: string;
        knownPolicyVersion?: number;
        ackedCommandIds?: string[];
        initialPolicy?: PolicyConfig;
        accounts?: unknown[];
        discoveredApps?: unknown[];
        runningApps?: unknown[];
        usageTodaySeconds?: Record<string, Record<string, number>>;
        recentLogs?: string[];
      };

      const deviceId = sanitizeDeviceId(payload.deviceId || payload.hostname);

      // Register device in device index
      const rawDevices = await env.GUARD_KV.get("devices:index");
      const deviceList: string[] = rawDevices ? JSON.parse(rawDevices) : [];
      if (!deviceList.includes(deviceId)) {
        deviceList.push(deviceId);
        await env.GUARD_KV.put("devices:index", JSON.stringify(deviceList));
      }

      // Save latest live status
      const statusObj = {
        deviceId,
        hostname: payload.hostname || deviceId,
        agentVersion: payload.agentVersion || "1.0.0",
        localTime: payload.localTime || "",
        localDate: payload.localDate || "",
        lastSeenUtc: new Date().toISOString(),
        accounts: payload.accounts || [],
        discoveredApps: payload.discoveredApps || [],
        runningApps: payload.runningApps || [],
        usageTodaySeconds: payload.usageTodaySeconds || {},
        recentLogs: payload.recentLogs || []
      };
      await env.GUARD_KV.put(`status:${deviceId}`, JSON.stringify(statusObj));

      // Seed initial policy from PC if Cloud KV has none yet
      let rawPolicy = await env.GUARD_KV.get(`policy:${deviceId}`);
      let policy: PolicyConfig;
      if (!rawPolicy) {
        policy = payload.initialPolicy || {
          version: 1,
          updatedAt: new Date().toISOString(),
          enabled: true,
          targetUsers: [],
          rules: []
        };
        if (!policy.version || policy.version < 1) policy.version = 1;
        await env.GUARD_KV.put(`policy:${deviceId}`, JSON.stringify(policy));
      } else {
        policy = JSON.parse(rawPolicy) as PolicyConfig;
      }

      // Dequeue acknowledged remote commands
      const rawCmds = await env.GUARD_KV.get(`commands:${deviceId}`);
      let cmds: RemoteCommand[] = rawCmds ? JSON.parse(rawCmds) : [];
      if (payload.ackedCommandIds && payload.ackedCommandIds.length > 0) {
        const ackSet = new Set(payload.ackedCommandIds);
        cmds = cmds.filter((c) => !ackSet.has(c.id));
        await env.GUARD_KV.put(`commands:${deviceId}`, JSON.stringify(cmds));
      }

      const knownVer = Number(payload.knownPolicyVersion || 0);
      const policyUpdated = knownVer !== policy.version;

      return jsonResp(200, {
        ok: true,
        serverTime: new Date().toISOString(),
        policyUpdated,
        policy: policyUpdated ? policy : null,
        commands: cmds
      });
    }

    // 3b. Windows Agent Screenshot Upload (POST /api/agent/screenshot) — ephemeral 10-min TTL
    if (path === "/api/agent/screenshot" && method === "POST") {
      if (!env.AGENT_API_TOKEN) {
        return jsonResp(500, { ok: false, error: "AGENT_API_TOKEN not configured" });
      }
      const authHeader = req.headers.get("Authorization") || "";
      const token = authHeader.startsWith("Bearer ") ? authHeader.slice(7).trim() : "";
      if (!timingSafeStringEqual(token, env.AGENT_API_TOKEN.trim())) {
        return jsonResp(401, { ok: false, error: "Invalid agent token" });
      }

      const shot = (await req.json()) as {
        ok?: boolean;
        deviceId?: string;
        capturedAtUtc?: string;
        localTime?: string;
        userSid?: string;
        userName?: string;
        width?: number;
        height?: number;
        statusMessage?: string;
        imageDataUrl?: string;
      };
      const deviceId = sanitizeDeviceId(shot.deviceId);
      const stored = {
        ok: Boolean(shot.ok),
        deviceId,
        capturedAtUtc: shot.capturedAtUtc || new Date().toISOString(),
        localTime: shot.localTime || "",
        userName: shot.userName || "",
        width: Number(shot.width || 0),
        height: Number(shot.height || 0),
        statusMessage: shot.statusMessage || "",
        imageDataUrl: shot.ok ? (shot.imageDataUrl || "") : ""
      };
      await env.GUARD_KV.put(`screenshot:${deviceId}`, JSON.stringify(stored), { expirationTtl: 600 });
      return jsonResp(200, { ok: true });
    }

    // 4. MSA-Authenticated Admin API (/api/admin/*)
    if (path.startsWith("/api/admin/")) {
      const admin = await getAuthenticatedAdmin(req, env);
      if (!admin) {
        return jsonResp(401, { ok: false, error: "请先使用授权的 Microsoft 账户 (MSA) 登录" });
      }

      if (path === "/api/admin/devices" && method === "GET") {
        const rawDevices = await env.GUARD_KV.get("devices:index");
        const devices: string[] = rawDevices ? JSON.parse(rawDevices) : [];
        return jsonResp(200, { ok: true, adminEmail: admin.email, devices });
      }

      if (path === "/api/admin/pair-info" && method === "GET") {
        return jsonResp(200, {
          ok: true,
          agentTokenHint: env.AGENT_API_TOKEN || "<请在 Worker Secret 中配置 AGENT_API_TOKEN>"
        });
      }

      const deviceId = sanitizeDeviceId(url.searchParams.get("deviceId"));

      if (path === "/api/admin/state" && method === "GET") {
        const [rawPolicy, rawStatus] = await Promise.all([
          env.GUARD_KV.get(`policy:${deviceId}`),
          env.GUARD_KV.get(`status:${deviceId}`)
        ]);
        return jsonResp(200, {
          ok: true,
          deviceId,
          policy: rawPolicy
            ? JSON.parse(rawPolicy)
            : { version: 1, updatedAt: new Date().toISOString(), enabled: true, targetUsers: [], rules: [] },
          status: rawStatus ? JSON.parse(rawStatus) : null
        });
      }

      if (path === "/api/admin/policy" && method === "POST") {
        const incoming = (await req.json()) as PolicyConfig;
        for (const r of incoming.rules || []) {
          if (!validateScheduleFormat(r.weekdaySchedule) || !validateScheduleFormat(r.weekendSchedule)) {
            return jsonResp(400, { ok: false, error: `应用「${r.appName}」的允许时段格式不正确` });
          }
        }
        const rawCurrent = await env.GUARD_KV.get(`policy:${deviceId}`);
        const currentVer = rawCurrent ? (JSON.parse(rawCurrent) as PolicyConfig).version || 0 : 0;
        const nextPolicy: PolicyConfig = {
          version: Math.max(currentVer, Number(incoming.version || 0)) + 1,
          updatedAt: new Date().toISOString(),
          enabled: incoming.enabled !== false,
          targetUsers: Array.isArray(incoming.targetUsers) ? incoming.targetUsers : [],
          rules: Array.isArray(incoming.rules) ? incoming.rules : []
        };
        await env.GUARD_KV.put(`policy:${deviceId}`, JSON.stringify(nextPolicy));
        return jsonResp(200, { ok: true, policy: nextPolicy });
      }

      if (path === "/api/admin/bonus" && method === "POST") {
        const body = (await req.json()) as { processName?: string; minutes?: number };
        if (!body.processName) return jsonResp(400, { ok: false, error: "缺少 processName" });
        const mins = Math.max(1, Math.min(240, Number(body.minutes || 15)));

        const rawCurrent = await env.GUARD_KV.get(`policy:${deviceId}`);
        if (!rawCurrent) return jsonResp(404, { ok: false, error: "尚未初始化设备策略" });
        const policy = JSON.parse(rawCurrent) as PolicyConfig;

        const rawStatus = await env.GUARD_KV.get(`status:${deviceId}`);
        const localDate = rawStatus
          ? ((JSON.parse(rawStatus) as { localDate?: string }).localDate || new Date().toISOString().slice(0, 10))
          : new Date().toISOString().slice(0, 10);

        const target = (policy.rules || []).find(
          (r) => r.processName.toLowerCase() === body.processName!.toLowerCase()
        );
        if (!target) return jsonResp(404, { ok: false, error: "未找到对应应用规则" });

        if (target.bonusDate !== localDate) {
          target.bonusDate = localDate;
          target.bonusMinutesToday = 0;
        }
        target.bonusMinutesToday = (target.bonusMinutesToday || 0) + mins;
        target.allowUntilUtc = new Date(Date.now() + mins * 60_000).toISOString();
        policy.version = (policy.version || 1) + 1;
        policy.updatedAt = new Date().toISOString();

        await env.GUARD_KV.put(`policy:${deviceId}`, JSON.stringify(policy));
        return jsonResp(200, { ok: true, policy });
      }

      if (path === "/api/admin/command" && method === "POST") {
        const body = (await req.json()) as { type?: string; payload?: Record<string, string> };
        if (!body.type) return jsonResp(400, { ok: false, error: "缺少指令类型" });
        const rawCmds = await env.GUARD_KV.get(`commands:${deviceId}`);
        const cmds: RemoteCommand[] = rawCmds ? JSON.parse(rawCmds) : [];
        cmds.push({
          id: `cmd_${Date.now()}_${Math.random().toString(36).slice(2, 7)}`,
          type: body.type,
          payload: body.payload || {},
          createdAt: new Date().toISOString()
        });
        await env.GUARD_KV.put(`commands:${deviceId}`, JSON.stringify(cmds.slice(-30)));
        return jsonResp(200, { ok: true });
      }

      if (path === "/api/admin/request-screenshot" && method === "POST") {
        const rawCmds = await env.GUARD_KV.get(`commands:${deviceId}`);
        let cmds: RemoteCommand[] = rawCmds ? JSON.parse(rawCmds) : [];
        cmds = cmds.filter((c) => c.type !== "capture_screenshot");
        const requestedAtUtc = new Date().toISOString();
        cmds.push({
          id: `cmd_shot_${Date.now()}`,
          type: "capture_screenshot",
          payload: {},
          createdAt: requestedAtUtc
        });
        await env.GUARD_KV.put(`commands:${deviceId}`, JSON.stringify(cmds.slice(-30)));
        return jsonResp(200, { ok: true, requestedAtUtc });
      }

      if (path === "/api/admin/screenshot" && method === "GET") {
        const rawShot = await env.GUARD_KV.get(`screenshot:${deviceId}`);
        return jsonResp(200, {
          ok: true,
          screenshot: rawShot ? JSON.parse(rawShot) : null
        });
      }
    }

    // 5. Serve Cloud Web Console SPA
    return new Response(renderWebConsoleHtml(env.MSA_CLIENT_ID || "", env.MSA_TENANT || "consumers"), {
      status: 200,
      headers: {
        "Content-Type": "text/html; charset=utf-8",
        "X-Frame-Options": "DENY",
        "Content-Security-Policy":
          "default-src 'self'; connect-src 'self' https://login.microsoftonline.com; style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline'; img-src 'self' data:;"
      }
    });
  }
};
