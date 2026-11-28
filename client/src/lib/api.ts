// @ts-nocheck
import { translations } from "../i18n";

export function normalizeProductUrl(c) {
  try {
    const f = new URL(c.replaceAll("&amp;", "&")),
      x = f.hostname.toLowerCase().replace(/^www\./, ""),
      d = f.pathname.split("/").filter(Boolean),
      p = d.findIndex((N) => N.toLowerCase() === "dp");
    return p >= 0 && d[p + 1]
      ? `${x}/dp/${d[p + 1].toLowerCase()}`
      : (x === "noon.com" || x.endsWith(".noon.com")) &&
          d.length >= 3 &&
          d.at(-1)?.toLowerCase() === "p"
        ? `${x}/${d[0].toLowerCase()}/${d.at(-2)?.toLowerCase()}/p`
        : `${x}${f.pathname.replace(/\/$/, "")}`.toLowerCase();
  } catch {
    return c.trim().toLowerCase();
  }
}

export const API_BASE_URL = "";

export const sanitizeImageUrl = (c, f) => {
  try {
    const image = new URL(
      c.replaceAll("&amp;", "&"),
      f || window.location.origin,
    );
    const host = image.hostname.toLowerCase();
    const ipLiteral =
      host.startsWith("[") || /^\d{1,3}(?:\.\d{1,3}){3}$/.test(host);
    const localHost =
      host === "localhost" ||
      host.endsWith(".localhost") ||
      host.endsWith(".local") ||
      host.endsWith(".internal");
    return !image.username &&
      !image.password &&
      !ipLiteral &&
      !localHost &&
      (!image.port || image.port === "80" || image.port === "443") &&
      (image.protocol === "https:" || image.protocol === "http:")
      ? image.href
      : "";
  } catch {
    return "";
  }
};

const productImageCache = new Map();
const productImageInFlight = new Map();

export async function resolveProductImage(productId, pageUrl, refresh = false) {
  const key = productId || `url:${pageUrl || ""}`;
  if (refresh) productImageCache.delete(key);
  if (productImageCache.has(key)) return productImageCache.get(key);
  if (!productId && !pageUrl) return "";
  if (!refresh && productImageInFlight.has(key))
    return productImageInFlight.get(key);
  const query = productId
    ? `productId=${encodeURIComponent(productId)}`
    : `url=${encodeURIComponent(pageUrl)}`;
  const promise = apiFetch(`/v1/products/image-resolve?${query}`)
    .then((p) => {
      const url = sanitizeImageUrl(
        typeof p === "string" ? p : p?.imageUrl || "",
      );
      productImageCache.set(key, url);
      return url;
    })
    .finally(() => {
      productImageInFlight.delete(key);
    });
  productImageInFlight.set(key, promise);
  return promise;
}

let refreshInFlight = null;

async function refreshSession() {
  const refreshToken = localStorage.getItem("pt-refresh");
  if (!refreshToken) return false;
  if (!refreshInFlight) {
    refreshInFlight = fetch(`${API_BASE_URL}/v1/auth/refresh`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ refreshToken }),
    })
      .then(async (response) => {
        const payload = await response.json().catch(() => null);
        const data = payload && "data" in payload ? payload.data : payload;
        if (!response.ok || !data?.accessToken) return false;
        localStorage.setItem("pt-token", data.accessToken);
        if (data.refreshToken)
          localStorage.setItem("pt-refresh", data.refreshToken);
        return true;
      })
      .catch(() => false)
      .finally(() => {
        refreshInFlight = null;
      });
  }
  const refreshed = await refreshInFlight;
  if (!refreshed) {
    localStorage.removeItem("pt-token");
    localStorage.removeItem("pt-name");
    localStorage.removeItem("pt-refresh");
    window.dispatchEvent(new Event("dealio-auth-expired"));
  }
  return refreshed;
}

async function request(c, f, token) {
  const d = await fetch(`${API_BASE_URL}${c}`, {
      ...f,
      headers: {
        "Content-Type": "application/json",
        ...(token ? { Authorization: `Bearer ${token}` } : {}),
        ...f.headers,
      },
    }),
    p = await d.json().catch(() => null);
  return { response: d, payload: p };
}

export async function apiFetch(c, f = {}) {
  let { response: d, payload: p } = await request(
    c,
    f,
    localStorage.getItem("pt-token"),
  );

  if (
    d.status === 401 &&
    !c.startsWith("/v1/auth/") &&
    (await refreshSession())
  ) {
    ({ response: d, payload: p } = await request(
      c,
      f,
      localStorage.getItem("pt-token"),
    ));
  }

  if (!d.ok || p?.success === false) {
    const locale = document.documentElement.lang.toLowerCase().startsWith("ar")
      ? translations.ar
      : translations.en;
    const serverMessage =
      typeof p?.error?.message === "string" && p.error.message.trim()
        ? p.error.message.trim()
        : typeof p?.message === "string" && p.message.trim()
          ? p.message.trim()
          : "";
    throw new Error(
      d.status >= 500 || !serverMessage ? locale.requestFailed : serverMessage,
    );
  }
  return p && "data" in p ? p.data : p;
}

export async function streamFirstCandidate(c, f) {
  return new Promise((x, d) => {
    const p = new EventSource(
        `${API_BASE_URL}/v1/products/search/stream?sessionId=${encodeURIComponent(c)}`,
      ),
      N = window.setTimeout(() => {
        (p.close(), d(new Error(f.previewVerificationTimeout)));
      }, 18e4),
      v = (U, S) => {
        (window.clearTimeout(N), p.close(), U ? d(U) : S && x(S));
      };
    (p.addEventListener("candidate", (U) => {
      try {
        const S = JSON.parse(U.data);
        S.payload && v(void 0, S.payload);
      } catch {
        v(new Error(f.previewDataUnreadable));
      }
    }),
      p.addEventListener("sourceFailed", () =>
        v(new Error(f.previewDetailsFailed)),
      ),
      (p.onerror = () => v(new Error(f.previewStreamInterrupted))));
  });
}

export const asUuid = (c) =>
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(c)
    ? c
    : void 0;
