// Büyük veri ölçümü: her uç nokta tek kullanıcıyla sırayla N kez çağrılır, ad bazında P50 / P95 yazılır.
// YALNIZCA yerel kurulum: powershell -File loadtest/kos.ps1 -Gun 730 -Senaryo olcum.js (bkz. docs/PERFORMANS.md)
import http from "k6/http";
import { check } from "k6";
export { setup } from "./yuk.js";

const BASE = __ENV.BASE || "http://127.0.0.1:5391";
const N = Number(__ENV.N || 20);
const day = (offset) => new Date(Date.now() - offset * 864e5).toISOString().slice(0, 10);
const YEAR = `from=${day(365)}&to=${day(1)}`;

export const ENDPOINTS = {
  "dashboard 7g": "/",
  "dashboard 30g": "/?days=30",
  "rapor 30g": "/Reports",
  "rapor 1 yıl": `/Reports?${YEAR}`,
  "rapor CSV 1 yıl": `/Reports/ExportCsv?${YEAR}`,
  "kapanış listesi": "/Portal/ShiftClosures",
  "kapanış ara hat": "/Portal/ShiftClosures?search=zeynep&line=HAT-02",
  "kapanış 100. sayfa": "/Portal/ShiftClosures?page=100",
  "kapanış CSV": "/Portal/ExportShiftClosuresCsv",
  "duruş listesi": "/Portal/DowntimeAnalysis",
  "duruş ara kategori": "/Portal/DowntimeAnalysis?search=rulman&category=Duru%C5%9F",
  "duruş CSV": "/Portal/ExportDowntimeCsv",
  "görevler": "/Portal/Tasks",
  "denetim izi": "/Security",
  "denetim kullanıcı ara": "/Security?actor=zeynep",
  "API kapanışlar": "/api/v1/shift-closures",
  "API OEE özeti": "/api/v1/oee/summary",
};

export const options = {
  noCookiesReset: true,
  setupTimeout: "120s",
  summaryTrendStats: ["med", "p(95)", "max"],
  scenarios: { olcum: { executor: "per-vu-iterations", vus: 1, iterations: N, maxDuration: "30m" } },
  thresholds: Object.fromEntries(Object.keys(ENDPOINTS).map((n) => [`http_req_duration{name:${n}}`, ["max>=0"]])),
};

export default function (cookies) {
  http.cookieJar().set(BASE, "FabrikaVerimlilik.Auth", cookies[0]);
  for (const [name, path] of Object.entries(ENDPOINTS)) {
    const res = http.get(`${BASE}${path}`, { tags: { name }, redirects: 0, timeout: "120s" });
    check(res, { [`200 ${name}`]: (r) => r.status === 200 });
  }
}
