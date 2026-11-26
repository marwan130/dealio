// @ts-nocheck
import { API_BASE_URL } from "../../lib/api";
import { cachedCrossRate, convertCurrency } from "../../lib/currency-client";
import {
  DealCardSkeleton,
  DealCardSkeletons,
} from "../../components/ui/skeletons";
import { DiscoverHome } from "./DiscoverHome";
import { Dropdown } from "../../components/ui/Dropdown";
import { EmptyState } from "../../components/ui/EmptyState";
import { Fragment, jsx, jsxs } from "react/jsx-runtime";
import { Icon } from "../../components/ui/Icon";
import { DisplayCurrencyContext } from "../../lib/i18n-context";
import { LoadingIndicator } from "../../components/ui/LoadingIndicator";
import { Price } from "../../components/ui/Price";
import { ProductImage } from "../../components/ui/ProductImage";
import { apiFetch } from "../../lib/api";
import { asUuid } from "../../lib/api";
import { marketCurrencyOf } from "../../lib/markets";
import { normalizeProductUrl } from "../../lib/api";
import {
  useCallback,
  useContext,
  useEffect,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
} from "react";
import { useLocale } from "../../lib/i18n-context";

export function DiscoverPage({
  query: c,
  categoryId: f,
  market: x,
  searchPulse: d,
  onSearch: p,
  onPreview: N,
  onCompare: v,
  compareIds: U,
  onOpen: S,
  onBack: back,
}) {
  const o = useLocale(),
    [A, Y] = useState([]),
    [w, le] = useState(false),
    [ae, se] = useState(false),
    [ie, O] = useState(0),
    z = useRef(0),
    $ = useRef(null),
    _ = useRef(null),
    visibleCandidateCount = useRef(0),
    loadMoreInFlight = useRef(false),
    sentinelLeftViewport = useRef(true);
  const displayCurrency = useContext(DisplayCurrencyContext);
  const pageRef = useRef(ie);
  pageRef.current = ie;
  useEffect(() => () => _.current?.close(), []);
  const [M, X] = useState(""),
    [G, Z] = useState("relevance"),
    re = useRef(G);
  re.current = G;
  const [xe, je] = useState(null),
    [te, be] = useState(""),
    [he, ne] = useState(void 0),
    [T, H] = useState(void 0),
    [I, ue] = useState(void 0),
    [g, k] = useState(void 0);
  useEffect(() => {
    const h = setTimeout(() => {
      (ue(he), k(T));
    }, 350);
    return () => clearTimeout(h);
  }, [he, T]);
  const searchGridRef = useRef(null),
    gridRoRef = useRef(null),
    [gridColumns, sg] = useState(4);
  const measureGrid = useCallback(() => {
    const grid = searchGridRef.current;
    if (!grid) return;
    const count = getComputedStyle(grid)
      .gridTemplateColumns.trim()
      .split(/\s+/)
      .filter(Boolean).length;
    if (count > 0) sg(count);
  }, []);
  const attachSearchGrid = useCallback(
    (node) => {
      searchGridRef.current = node;
      gridRoRef.current?.disconnect();
      gridRoRef.current = null;
      if (!node) return;
      measureGrid();
      const ro = new ResizeObserver(measureGrid);
      ro.observe(node);
      gridRoRef.current = ro;
    },
    [measureGrid],
  );
  useEffect(() => () => gridRoRef.current?.disconnect(), []);
  const [K, Q] = useState([]),
    [ee, me] = useState(true),
    [B, Te] = useState({}),
    loadMoreObserver = useRef(null),
    aeRef = useRef(false),
    J = useCallback(
      async (h, W, F, de = 0, Ne = false) => {
        if (!h.trim() || (Ne && loadMoreInFlight.current)) return;
        if (!Ne) sentinelLeftViewport.current = true;
        const Ce = ++z.current;
        if (W != null && F != null && W > F) {
          (_.current?.close(),
            (_.current = null),
            le(false),
            X(o.discoverPriceRangeError));
          return;
        }
        ((loadMoreInFlight.current = true),
          le(true),
          X(""),
          Ne || (Y([]), se(false), O(0), (visibleCandidateCount.current = 0)));
        const Be = new URLSearchParams({
          Query: h.trim(),
          SortBy: re.current,
          Page: String(de),
          ...(x ? { Market: x } : {}),
          ...(f ? { CategoryId: f } : {}),
        });
        const referenceCurrency = marketCurrencyOf(x) || "EGP";
        let priceMin = W,
          priceMax = F;
        if (
          displayCurrency &&
          referenceCurrency &&
          displayCurrency.toUpperCase() !== referenceCurrency &&
          (W != null || F != null)
        ) {
          try {
            const [cMin, cMax] = await Promise.all([
              W != null
                ? convertCurrency(W, displayCurrency, referenceCurrency)
                : null,
              F != null
                ? convertCurrency(F, displayCurrency, referenceCurrency)
                : null,
            ]);
            if (
              (W != null && cMin?.amount == null) ||
              (F != null && cMax?.amount == null)
            )
              priceMin = priceMax = null;
            else {
              priceMin = cMin?.amount ?? null;
              priceMax = cMax?.amount ?? null;
            }
          } catch {
            priceMin = priceMax = null;
          }
        }
        // Catalog-first natural-language search. The endpoint parses the
        // query, ranks the stored catalog with pgvector and answers in
        // milliseconds once its caches are warm. When the catalog has no
        // match (or the AI features are off) the live store discovery below
        // still runs, so this is a fast path, not a replacement.
        if (!Ne && de === 0) {
          try {
            const nl = new URLSearchParams({
              q: h.trim(),
              limit: "24",
              ...(re.current && re.current !== "relevance"
                ? { sortBy: re.current }
                : {}),
              ...(x ? { market: x } : {}),
              ...(f ? { categoryId: f } : {}),
            });
            priceMin != null && nl.set("minPrice", String(priceMin));
            priceMax != null && nl.set("maxPrice", String(priceMax));
            const nlData = await apiFetch(`/v1/products/natural-search?${nl}`);
            // A newer search owns the state now (typing, filter change, or
            // unmount). Starting the SSE fallback here would overwrite it.
            if (Ce !== z.current) return;
            const nlCards = (nlData?.content || []).map((item) => ({
              productId: item.productId,
              name: item.name,
              brand: item.brand,
              price: item.lowestPrice,
              currency: item.currency || item.currencyCode,
              storeName: o.dashFeedStores(item.storeCount || 1),
              imageUrl: item.primaryImage,
              // The server already scoped this result set to the selected
              // market; the client-side market filter must not drop it again.
              natural: true,
            }));
            if (nlCards.length > 0) {
              (Y(nlCards),
                se(false),
                O(0),
                (visibleCandidateCount.current = nlCards.length),
                (loadMoreInFlight.current = false),
                le(false));
              return;
            }
          } catch (error) {
            if (Ce !== z.current) return;
            console.warn(
              "Natural search unavailable, falling back to live store discovery",
              error,
            );
          }
        }
        const ht = `dealio-search:v6:${h.trim().toLowerCase()}:${x || "all"}:${f || "all"}:${W ?? ""}:${F ?? ""}:${re.current}:${de}:${displayCurrency || ""}`,
          Dt = sessionStorage.getItem(ht);
        (Dt && Be.set("sessionId", Dt), _.current?.close());
        (priceMin != null && Be.set("MinPrice", String(priceMin)),
          priceMax != null && Be.set("MaxPrice", String(priceMax)));
        const at = new EventSource(
          `${API_BASE_URL}/v1/products/search/stream?${Be}`,
        );
        _.current = at;
        const Ft = (lt) => {
          try {
            const xt = JSON.parse(lt.data);
            xt.sessionId && sessionStorage.setItem(ht, xt.sessionId);
          } catch (error) {
            console.warn(
              "Unreadable search progress event, the session id was not stored",
              error,
            );
          }
        };
        (await new Promise((lt) => {
          let xt = false;
          const Ia = () => {
            xt ||
              ((xt = true),
              at.close(),
              _.current === at && (_.current = null),
              lt());
          };
          (at.addEventListener("candidate", (nt) => {
            if (Ce === z.current)
              try {
                const Ue = JSON.parse(nt.data);
                Ft(nt);
                visibleCandidateCount.current++;
                const Pt = normalizeProductUrl(Ue.payload.productUrl);
                Y((Xe) => {
                  const qt = Xe.findIndex(
                    (aa) => normalizeProductUrl(aa.productUrl) === Pt,
                  );
                  if (qt < 0) return [...Xe, Ue.payload];
                  const Rt = [...Xe];
                  return (
                    (Rt[qt] = {
                      ...Xe[qt],
                      ...Ue.payload,
                      imageUrl: Ue.payload.imageUrl || Xe[qt].imageUrl,
                      price:
                        Ue.payload.price && Ue.payload.price > 0
                          ? Ue.payload.price
                          : Xe[qt].price,
                      currency: Ue.payload.currency || Xe[qt].currency,
                      isVerified: Xe[qt].isVerified || Ue.payload.isVerified,
                    }),
                    Rt
                  );
                });
              } catch (error) {
                console.warn(
                  "Unreadable discovery candidate event, that candidate was dropped",
                  error,
                );
              }
          }),
            at.addEventListener("progress", Ft),
            at.addEventListener("sourceFailed", (nt) => {
              if (Ce === z.current)
                try {
                  const Ue = JSON.parse(nt.data);
                  if (
                    (Ft(nt),
                    /candidate could not be verified from its product page/i.test(
                      Ue.payload.reason,
                    ))
                  )
                    return;
                  X(o.discoverSomeFailed);
                } catch {
                  X(o.discoverSomeFailed);
                }
            }),
            at.addEventListener("discoveryCompleted", (nt) => {
              if (Ce === z.current && visibleCandidateCount.current > 0) {
                Ft(nt);
              }
            }),
            at.addEventListener("completed", (nt) => {
              if (Ce === z.current) {
                try {
                  const Ue = JSON.parse(nt.data);
                  (Ft(nt), se(Ue.payload?.hasMore === true));
                } catch (error) {
                  console.warn(
                    "Unreadable discovery completed event, defaulting to more pages available",
                    error,
                  );
                }
                (sessionStorage.removeItem(ht), O(de), Ia());
              }
            }),
            at.addEventListener("failed", (nt) => {
              Ce === z.current &&
                (Ft(nt),
                X(o.discoverTemporarilyUnavailable),
                se(false),
                sessionStorage.removeItem(ht),
                Ia());
            }),
            (at.onerror = () => {
              Ce === z.current &&
                !xt &&
                at.readyState === EventSource.CLOSED &&
                (X((nt) => nt || o.discoverTemporarilyUnavailable), Ia());
            }),
            at.addEventListener("progress", () => {}));
        }),
          Ce === z.current && ((loadMoreInFlight.current = false), le(false)));
      },
      [x, f, o, displayCurrency],
    );
  aeRef.current = ae;
  const syncSentinelObserver = useCallback(() => {
    loadMoreObserver.current?.disconnect();
    loadMoreObserver.current = null;
    const h = $.current;
    if (!h || !aeRef.current || !c) return;
    const W = new IntersectionObserver(
      (F) => {
        const de = F.some((Ne) => Ne.isIntersecting);
        if (!de) {
          sentinelLeftViewport.current = true;
          return;
        }
        if (!sentinelLeftViewport.current || loadMoreInFlight.current) return;
        sentinelLeftViewport.current = false;
        J(c, I, g, pageRef.current + 1, true);
      },
      { rootMargin: "80px 0px" },
    );
    ((loadMoreObserver.current = W), W.observe(h));
  }, [c, J, I, g]);
  useEffect(() => {
    syncSentinelObserver();
    return () => {
      loadMoreObserver.current?.disconnect();
      loadMoreObserver.current = null;
    };
  }, [syncSentinelObserver, ae]);
  (useEffect(() => {
    c && J(c, I, g);
  }, [c, d, J, I, g]),
    useEffect(() => {
      let h = true;
      return (
        apiFetch("/v1/discovery/overview")
          .then((W) => {
            h && (je(W), be(""));
          })
          .catch(() => {
            h && be(o.overviewHighlightsUnavailable);
          }),
        apiFetch("/v1/price-history/drops/recent?size=12")
          .then((W) => {
            if (!h) return;
            Q(W);
            const F = [...new Set(W.map((de) => de.productId))];
            Promise.all(
              F.map(async (de) => {
                try {
                  const Ne = await apiFetch(`/v1/products/${de}`);
                  return [de, Ne.primaryImage || ""];
                } catch {
                  return [de, ""];
                }
              }),
            ).then((de) => {
              h && Te(Object.fromEntries(de));
            });
          })
          .catch((error) =>
            console.warn(
              "Product images for the discovered list could not be fetched",
              error,
            ),
          )
          .finally(() => {
            h && me(false);
          }),
        () => {
          h = false;
        }
      );
    }, [o]));
  const pe = useMemo(() => {
      let h = x ? A.filter((F) => F.natural || F.marketCode === x) : A;
      if (he == null && T == null) return h;
      const shown = (F) => {
        if (F.price == null || F.price <= 0) return false;
        if (!displayCurrency)
          return (he == null || F.price >= he) && (T == null || F.price <= T);
        const r = cachedCrossRate(F.currency || "", displayCurrency);
        if (r == null) return true;
        const bound = F.price * r;
        return (he == null || bound >= he) && (T == null || bound <= T);
      };
      return h.filter(shown);
    }, [A, x, he, T, displayCurrency]),
    tt = useMemo(() => {
      const h = [...pe],
        W = (F, de, Ne = 1) => {
          const Ce = F.currency.localeCompare(de.currency);
          if (Ce) return Ce;
          const Be = F.price == null || F.price <= 0,
            ht = de.price == null || de.price <= 0;
          return Be !== ht ? (Be ? 1 : -1) : Be ? 0 : Ne * (F.price - de.price);
        };
      switch (G) {
        case "price_asc":
        case "price":
          return h.sort((F, de) => W(F, de));
        case "price_desc":
          return h.sort((F, de) => W(F, de, -1));
        case "verified":
          return h.sort(W);
        case "store":
          return h.sort((F, de) =>
            (F.storeName || "").localeCompare(de.storeName || ""),
          );
        case "name":
          return h.sort((F, de) => (F.name || "").localeCompare(de.name || ""));
        default:
          return h;
      }
    }, [pe, G]);
  return jsxs(Fragment, {
    children: [
      c &&
        jsx("div", {
          className: "page-heading deals-page-heading",
          style: { marginBottom: 0 },
          children: jsxs("div", {
            children: [
              c &&
                jsxs("button", {
                  type: "button",
                  className: "discover-back-button",
                  onClick: back,
                  children: [
                    jsx(Icon, {
                      name:
                        document.documentElement.dir === "rtl"
                          ? "chevron-right"
                          : "chevron-left",
                    }),
                    o.discoverBack,
                  ],
                }),
              jsx("div", {
                className: "eyebrow",
                children: o.discoverSearchResultsEyebrow,
              }),
              jsx("h1", {
                style: { margin: 0 },
                children: o.discoverSearchResultsHeading(c),
              }),
            ],
          }),
        }),
      !c &&
        jsx(DiscoverHome, {
          onSearch: p,
          drops: K,
          dropImages: B,
          dropsLoading: ee,
          overview: xe,
          overviewNote: te,
          onOpen: S,
          onCompare: v,
          compareIds: U,
        }),
      c &&
        jsxs(Fragment, {
          children: [
            jsxs("div", {
              className: "toolbar discover-toolbar",
              children: [
                jsxs("label", {
                  className: "sort-control",
                  children: [
                    jsx("span", {
                      className: "sort-control-label",
                      children: o.discoverSortLabel,
                    }),
                    jsx(Dropdown, {
                      className: "filter-dropdown",
                      ariaLabel: o.discoverSortLabel,
                      value: G,
                      options: [
                        { value: "relevance", label: o.discoverSortRelevance },
                        { value: "price_asc", label: o.discoverSortPriceAsc },
                        { value: "price_desc", label: o.discoverSortPriceDesc },
                        { value: "store", label: o.discoverSortStore },
                        { value: "name", label: o.discoverSortName },
                      ],
                      onChange: Z,
                    }),
                  ],
                }),
                jsxs("div", {
                  className: "discover-price-filter",
                  role: "group",
                  "aria-label": o.discoverPriceFilter,
                  children: [
                    jsxs("span", {
                      className: "discover-price-label",
                      children: [
                        o.discoverPriceFilter,
                        displayCurrency
                          ? ` \xB7 ${displayCurrency}`
                          : x
                            ? ` \xB7 ${marketCurrencyOf(x)}`
                            : ` \xB7 ${o.discoverStoreCurrencyLabel}`,
                      ],
                    }),
                    jsxs("div", {
                      className: "discover-price-row",
                      children: [
                        jsx("input", {
                          type: "number",
                          min: "0",
                          step: "0.01",
                          inputMode: "decimal",
                          placeholder: "Min",
                          value: he ?? "",
                          onChange: (h) =>
                            ne(
                              h.target.value === ""
                                ? void 0
                                : Math.max(0, Number(h.target.value)),
                            ),
                          className: "price-number-input",
                          "aria-label": o.discoverMinPrice,
                        }),
                        jsx("span", {
                          className: "price-sep",
                          children: "\u2014",
                        }),
                        jsx("input", {
                          type: "number",
                          min: "0",
                          step: "0.01",
                          inputMode: "decimal",
                          placeholder: "Max",
                          value: T ?? "",
                          onChange: (h) =>
                            H(
                              h.target.value === ""
                                ? void 0
                                : Math.max(0, Number(h.target.value)),
                            ),
                          className: "price-number-input",
                          "aria-label": o.discoverMaxPrice,
                        }),
                        (he != null || T != null) &&
                          jsx("button", {
                            type: "button",
                            className: "clear-price-btn",
                            onClick: () => {
                              (ne(void 0), H(void 0));
                            },
                            children: o.discoverClearPrice,
                          }),
                      ],
                    }),
                  ],
                }),
              ],
            }),
            w &&
              jsx(LoadingIndicator, {
                className: "search-loading-indicator--top",
                label: A.length
                  ? o.discoverSearching
                  : o.discoverSearchingStores,
              }),
            w &&
              A.length === 0 &&
              jsx(DealCardSkeletons, {
                count: Math.ceil(12 / Math.max(1, gridColumns)) * gridColumns,
                gridRef: attachSearchGrid,
              }),
            tt.length > 0
              ? jsxs("div", {
                  className: "deal-cards-grid search-cards-grid",
                  ref: attachSearchGrid,
                  children: [
                    tt.map((h, W) => {
                      const F = asUuid(h.productId) || asUuid(h.productUrl),
                        de = h.country || h.marketCode || o.discoverStore;
                      return jsxs(
                        "article",
                        {
                          className: "deal-card search-card",
                          children: [
                            jsxs("div", {
                              className: "deal-card-photo-wrap",
                              onErrorCapture: (Ne) => {
                                Ne.target instanceof HTMLImageElement &&
                                  (Ne.target.hidden = true);
                              },
                              children: [
                                jsx(ProductImage, {
                                  source: h.imageUrl,
                                  baseUrl: h.productUrl,
                                  productId: h.productId,
                                  alt: h.name,
                                  layered: true,
                                  loading: "lazy",
                                }),
                              ],
                            }),
                            jsxs("div", {
                              className: "deal-card-body",
                              children: [
                                jsxs("div", {
                                  className: "deal-card-meta",
                                  children: [
                                    jsx("span", { children: h.storeName }),
                                    " \xB7 ",
                                    jsx("span", { children: de }),
                                    " \xB7 ",
                                    jsx("span", {
                                      className: "stock-state",
                                      children:
                                        h.inStock === true
                                          ? o.discoverInStock
                                          : h.inStock === false
                                            ? o.discoverOutOfStock
                                            : null,
                                    }),
                                  ],
                                }),
                                jsx("button", {
                                  className: "deal-card-title-link",
                                  onClick: () => S(h),
                                  children: h.name,
                                }),
                                jsx("div", {
                                  className: "deal-card-pricing",
                                  children:
                                    h.price != null && h.price > 0
                                      ? jsxs("div", {
                                          className: "deal-price-row",
                                          children: [
                                            jsx(Price, {
                                              className: "deal-current-price",
                                              amount: h.price,
                                              currencyCode: h.currency,
                                            }),
                                          ],
                                        })
                                      : jsx("strong", {
                                          className: "deal-current-price",
                                          children: "—",
                                        }),
                                }),
                                jsxs("div", {
                                  className: "deal-card-actions",
                                  children: [
                                    jsx("button", {
                                      className:
                                        "button button--primary button--small",
                                      disabled: !(h.price > 0) || !h.currency,
                                      onClick: () => N(h),
                                      children: o.discoverTrackPrice,
                                    }),
                                    F &&
                                      jsx("button", {
                                        className: `button ${U.includes(F) ? "button--tonal" : "button--quiet"} button--small compare-text`,
                                        onClick: () => v(F),
                                        children: U.includes(F)
                                          ? o.discoverCompared
                                          : o.discoverCompare,
                                      }),
                                    // Natural-search cards come from the
                                    // catalog and have no marketplace URL; a
                                    // link with no href is a dead control.
                                    h.productUrl &&
                                      jsxs("a", {
                                        className: "quiet-link",
                                        href: h.productUrl,
                                        target: "_blank",
                                        rel: "noreferrer",
                                        children: [
                                          o.discoverStore,
                                          " ",
                                          jsx(Icon, { name: "external" }),
                                        ],
                                      }),
                                  ],
                                }),
                              ],
                            }),
                          ],
                        },
                        `${F || normalizeProductUrl(h.productUrl) || W}`,
                      );
                    }),
                    (w || ae) &&
                      Array.from({
                        length:
                          Math.ceil(
                            (tt.length +
                              (tt.length < 12 ? 12 - tt.length : 3)) /
                              gridColumns,
                          ) *
                            gridColumns -
                          tt.length,
                      }).map((F, de) =>
                        jsx(
                          DealCardSkeleton,
                          { index: tt.length + de },
                          `skel-${tt.length + de}`,
                        ),
                      ),
                    ae &&
                      jsxs("div", {
                        ref: (h) => {
                          $.current = h;
                          syncSentinelObserver();
                        },
                        className: "search-load-more",
                        "aria-live": "polite",
                        children: [
                          jsx(LoadingIndicator, {
                            className: "search-loading-indicator--load-more",
                            label: o.discoverStillSearching,
                          }),
                        ],
                      }),
                  ],
                })
              : !w &&
                (M
                  ? jsx(EmptyState, {
                      className: "discover-search-error",
                      title: M,
                      body: o.discoverSearchRetryMessage,
                      action: jsx("button", {
                        type: "button",
                        className: "button button--quiet",
                        onClick: () => J(c, I, g),
                        children: o.discoverTryAgain,
                      }),
                    })
                  : jsx(EmptyState, {
                      title: o.discoverNoResults,
                      body: o.discoverNoResultsBody,
                    })),
          ],
        }),
    ],
  });
}
