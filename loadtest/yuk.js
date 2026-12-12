// k6 yük senaryosu. YALNIZCA kendi yerel kurulumunuza karşı koşun (bkz. docs/PERFORMANS.md).
//   k6 run -e VUS=50 -e DURATION=60s -e PASSWORD=<seed şifresi> loadtest/yuk.js
import http from "k6/http";
import { check, sleep } from "k6";
import exec from "k6/execution";
import { WebSocket } from "k6/websockets";

const BASE = __ENV.BASE || "http://127.0.0.1:5391";
if (!/^http:\/\/(127\.0\.0\.1|localhost)(:\d+)?$/.test(BASE)) throw new Error("Yük testi yalnızca yerel adrese atılır.");

const VUS = Number(__ENV.VUS || 10);
const DURATION = __ENV.DURATION || "30s";
const RAMP = __ENV.RAMP || "10s"; // kullanıcılar bu sürede kademeli gelir; 0s = hepsi aynı anda
const SEED_PASSWORD = __ENV.PASSWORD;
const NEW_PASSWORD = "Yuk-Testi-Sifre-2027k";
const WS_VUS = Math.max(1, Math.round(VUS / 10));
// Varsayılan: yönetici + mühendis (ölçülen sayfaların hepsine yetkili). Demo verisi yoksa: -e USERS=admin
const USERS = (__ENV.USERS || "selin.dogan,zeynep.koc").split(",");

export const options = {
  noCookiesReset: true,
  summaryTrendStats: ["avg", "p(95)", "max"],
  scenarios: {
    http: kademeli(Math.max(1, VUS - WS_VUS), "gezinme"),
    canli: kademeli(WS_VUS, "canliKanal"),
  },
  thresholds: {
    http_req_failed: ["rate<0.01"],
    "http_req_duration{expected_response:true}": [`p(95)<${__ENV.P95 || 2000}`],
    checks: ["rate>0.99"],
    // Uç nokta bazında süreyi özete yazdırmak için (her zaman geçer).
    ...Object.fromEntries(["/", "/api/v1/shift-closures", "/api/v1/oee/summary", "/api/v1/lines", "/api/v1/me",
      "/Portal/ShiftClosures", "/Portal/DowntimeAnalysis", "/Portal/Tasks", "/Portal/Attendance",
      "/Portal/LeaveRequests", "POST durus"].map((n) => [`http_req_duration{name:${n}}`, ["max>=0"]])),
  },
};

function kademeli(vus, exec) {
  return { executor: "ramping-vus", exec, gracefulStop: "5s", gracefulRampDown: "0s",
    stages: [{ duration: RAMP, target: vus }, { duration: DURATION, target: vus }] };
}

const tokenOf = (res) => res.html().find("input[name=__RequestVerificationToken]").first().attr("value");

// Her kullanıcı bir kez giriş yapar (ilk girişte zorunlu şifre değişikliği dahil); VU'lar oturum çerezini paylaşır.
export function setup() {
  return USERS.map((user) => {
    http.cookieJar().clear(BASE);
    const login = (password) => {
      const form = http.get(`${BASE}/Account/Login`);
      return http.post(`${BASE}/Account/Login`,
        { username: user, password, __RequestVerificationToken: tokenOf(form) });
    };
    let res = login(SEED_PASSWORD);
    if (res.url.includes("ChangePassword")) {
      res = http.post(`${BASE}/Account/ChangePassword`, {
        currentPassword: SEED_PASSWORD, newPassword: NEW_PASSWORD, confirmPassword: NEW_PASSWORD,
        __RequestVerificationToken: tokenOf(res),
      });
    } else if (res.url.includes("Login")) {
      res = login(NEW_PASSWORD);
    }
    const cookie = http.cookieJar().cookiesForURL(BASE)["FabrikaVerimlilik.Auth"];
    if (!cookie) exec.test.abort(`Giriş başarısız: ${user} (${res.status} ${res.url})`);
    return cookie[0];
  });
}

function oturum(cookies) {
  http.cookieJar().set(BASE, "FabrikaVerimlilik.Auth", cookies[exec.vu.idInTest % cookies.length]);
}

const get = (path, name) => {
  const res = http.get(`${BASE}${path}`, { tags: { name: name || path }, redirects: 0 });
  check(res, { [`200 ${name || path}`]: (r) => r.status === 200 });
  return res;
};

const PAGES = ["/Portal/ShiftClosures", "/Portal/DowntimeAnalysis", "/Portal/Tasks", "/Portal/Attendance", "/Portal/LeaveRequests"];
const APIS = ["/api/v1/shift-closures", "/api/v1/oee/summary", "/api/v1/lines", "/api/v1/me"];
const pick = (list) => list[Math.floor(Math.random() * list.length)];

export function gezinme(cookies) {
  oturum(cookies);
  const dice = Math.random();
  if (dice < 0.35) get("/");
  else if (dice < 0.65) get(pick(PAGES));
  else if (dice < 0.9) get(pick(APIS));
  else {
    // Duruş kaydı: formu aç, antiforgery token'ı al, gönder.
    const page = get("/Portal/DowntimeAnalysis", "form");
    const res = http.post(`${BASE}/Portal/AddDowntimeRecord`, {
      code: `K6-${exec.vu.idInTest}-${exec.vu.iterationInScenario}-${Date.now() % 100000}`,
      category: "Duruş", title: "Yük testi duruşu", lineCode: "HAT-01", impactMinutesOrQty: "5", owner: "k6",
      __RequestVerificationToken: tokenOf(page),
    }, { tags: { name: "POST durus" }, redirects: 0 });
    check(res, { "kayıt 302": (r) => r.status === 302 });
  }
  sleep(1);
}

export function canliKanal(cookies) {
  oturum(cookies);
  const negotiate = http.post(`${BASE}/hubs/live/negotiate?negotiateVersion=1`, null, { tags: { name: "negotiate" } });
  if (!check(negotiate, { "negotiate 200": (r) => r.status === 200 })) return sleep(1);
  const url = `${BASE.replace("http", "ws")}/hubs/live?id=${negotiate.json("connectionToken")}`;
  const ws = new WebSocket(url, null, {
    headers: { Cookie: `FabrikaVerimlilik.Auth=${cookies[exec.vu.idInTest % cookies.length]}` },
  });
  let ready = false;
  ws.onopen = () => ws.send('{"protocol":"json","version":1}\x1e');
  ws.onmessage = (e) => {
    if (!ready) ready = check(e.data, { "ws el sıkışma": (d) => d.startsWith("{}") });
  };
  ws.onerror = () => check(null, { "ws hatasız": () => false });
  // 20 sn bağlı kal (SignalR istemcisi gibi 15 sn'de bir ping), sonra yeniden bağlan.
  const ping = setInterval(() => ws.send('{"type":6}\x1e'), 10000);
  setTimeout(() => { clearInterval(ping); ws.close(); }, 20000);
}
