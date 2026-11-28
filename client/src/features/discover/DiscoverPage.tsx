// @ts-nocheck
import { API_BASE_URL } from "../../lib/api";
import { cachedCrossRate, warmRates } from "../../lib/currency-client";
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
  useEffect(() => {
    void warmRates();
  }, []);
  useEffect(() => {
    if (c) setStoreView(null);
  }, [c]);
  const [K, Q] = useState([]),
    [ee, me] = useState(true),
    [B, Te] = useState({}),
    loadMoreObserver = useRef(null),
    aeRef = useRef(false),
    storesRef = useRef(null),
    [storeView, setStoreView] = useState(null),
    loadStore = useCallback(
      async (store) => {
        if (!store?.storeId) return;
        const seq = ++z.current;
        (_.current?.close(), (_.current = null));
        (le(true),
          X(""),
          Y([]),
          se(false),
          O(0),
          (visibleCandidateCount.current = 0));
        try {
          const rows = await apiFetch(`/v1/listings/by-store/${store.storeId}`);
          if (seq !== z.current) return;
          const cards = (Array.isArray(rows) ? rows : [])
            .filter(
              (row) =>
                row.isActive &&
                !row.isExcluded &&
                row.currentPrice > 0 &&
                /^[A-Za-z]{3}$/.test(row.currencyCode || ""),
            )
            .map((row) => ({
              productId: row.productId,
              name: row.productName,
              price: row.currentPrice,
              currency: row.currencyCode,
              storeName: row.storeName,
              imageUrl: "",
              // The listing already belongs to the store the shopper picked;
              // do not let the market filter drop it again.
              natural: true,
            }));
          (Y(cards),
            O(0),
            (visibleCandidateCount.current = cards.length),
            le(false));
          const ids = [...new Set(cards.map((card) => card.productId))].slice(
            0,
            24,
          );
          Promise.all(
            ids.map(async (productId) => {
              try {
                const product = await apiFetch(`/v1/products/${productId}`);
                return [productId, product?.primaryImage || ""];
              } catch {
                return [productId, ""];
              }
            }),
          ).then((pairs) => {
            if (seq !== z.current) return;
            const images = Object.fromEntries(pairs);
            Y((current) =>
              current.map((card) =>
                images[card.productId]
                  ? { ...card, imageUrl: images[card.productId] }
                  : card,
              ),
            );
          });
        } catch {
          if (seq === z.current)
            (le(false), X(o.discoverTemporarilyUnavailable));
        }
      },
      [o],
    ),
    findStoreMatch = useCallback(async (text) => {
      const needle = text
        .trim()
        .toLowerCase()
        .replace(/^www\./, "");
      if (needle.length < 3) return null;
      try {
        storesRef.current ||= apiFetch("/v1/stores").catch(() => {
          storesRef.current = null;
          return null;
        });
        const list = await storesRef.current;
        if (!Array.isArray(list)) return null;
        // "noon" matches both supermall.noon.com and www.noon.com. Prefer the
        // domain root, then the shortest name, so a store query lands on the
        // canonical store instead of whichever row the API happened to return
        // first.
        const rank = (name) => {
          if (name === needle || name.startsWith(`${needle}.`)) return 0;
          if (name.includes(needle) || needle.includes(name)) return 1;
          return 2;
        };
        const matches = list
          .map((store) => ({
            store,
            name: String(store.name || "")
              .toLowerCase()
              .replace(/^www\./, ""),
          }))
          .filter((entry) => entry.name && rank(entry.name) < 2)
          .sort(
            (a, b) =>
              rank(a.name) - rank(b.name) ||
              a.name.length - b.name.length ||
              a.name.localeCompare(b.name),
          );
        return matches[0]?.store || null;
      } catch {
        return null;
      }
    }, []),
    openStore = useCallback(
      (store) => {
        if (!store?.storeId) return;
        back?.();
        setStoreView(store);
        void loadStore(store);
      },
      [back, loadStore],
    ),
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
        // Catalog-first natural-language search. The endpoint parses the
        // query, ranks the stored catalog with pgvector and answers in
        // milliseconds once its caches are warm. Catalog rows are only a
        // preview: the live store discovery below always runs afterwards so
        // a product that already exists in the catalog still picks up the
        // offers the stores return, instead of stopping at one cached card.
        let catalogCount = 0;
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
              country: item.brand || undefined,
              imageUrl: item.primaryImage,
              // The server already scoped this result set to the selected
              // market; the client-side market filter must not drop it again.
              natural: true,
            }));
            if (nlCards.length > 0) {
              catalogCount = nlCards.length;
              (Y(nlCards),
                se(false),
                O(0),
                // Only streamed discovery events count as live candidates;
                // the catalog preview must not suppress the discovery events.
                (visibleCandidateCount.current = 0));
            }
          } catch (error) {
            if (Ce !== z.current) return;
            console.warn(
              "Natural search unavailable, falling back to live store discovery",
              error,
            );
          }
        }
        // A query that names a store ("noon", "amazon.eg") has no product
        // rows to match. Resolve it to that store's listings instead of
        // returning an empty grid.
        if (!Ne && de === 0 && catalogCount === 0) {
          const matchedStore = await findStoreMatch(h);
          if (Ce !== z.current) return;
          if (matchedStore) {
            setStoreView(matchedStore);
            await loadStore(matchedStore);
            return;
          }
        }
        const ht = `dealio-search:v7:${h.trim().toLowerCase()}:${x || "all"}:${f || "all"}:${W ?? ""}:${F ?? ""}:${re.current}:${de}`,
          Dt = sessionStorage.getItem(ht);
        (Dt && Be.set("sessionId", Dt), _.current?.close());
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
                const Pt = Ue.payload.productUrl
                  ? normalizeProductUrl(Ue.payload.productUrl)
                  : "";
                Y((Xe) => {
                  // Catalog preview cards have no product URL yet, so match
                  // them by product id first and fall back to the offer URL.
                  const byProduct = Ue.payload.productId
                    ? Xe.findIndex(
                        (aa) => aa.productId === Ue.payload.productId,
                      )
                    : -1;
                  const byUrl = Pt
                    ? Xe.findIndex(
                        (aa) =>
                          aa.productUrl &&
                          normalizeProductUrl(aa.productUrl) === Pt,
                      )
                    : -1;
                  const qt = byProduct >= 0 ? byProduct : byUrl;
                  if (qt < 0) return [...Xe, Ue.payload];
                  const Rt = [...Xe];
                  Rt[qt] = {
                    ...Xe[qt],
                    ...Ue.payload,
                    imageUrl: Ue.payload.imageUrl || Xe[qt].imageUrl,
                    price:
                      Ue.payload.price && Ue.payload.price > 0
                        ? Ue.payload.price
                        : Xe[qt].price,
                    currency: Ue.payload.currency || Xe[qt].currency,
                    isVerified: Xe[qt].isVerified || Ue.payload.isVerified,
                  };
                  // A verified event can reveal the product id of a catalog
                  // card already on screen. Fold that live duplicate into the
                  // catalog card instead of showing the product twice.
                  if (byProduct >= 0 && byUrl >= 0 && byProduct !== byUrl) {
                    Rt.splice(byUrl, 1);
                  }
                  return Rt;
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
                  // Catalog results are already on screen, so a single
                  // discovery source going quiet is not a failed search.
                  if (catalogCount > 0) return;
                  X(o.discoverSomeFailed);
                } catch {
                  if (catalogCount === 0) X(o.discoverSomeFailed);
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
                catalogCount === 0 && X(o.discoverTemporarilyUnavailable),
                se(false),
                sessionStorage.removeItem(ht),
                Ia());
            }),
            (at.onerror = () => {
              Ce === z.current &&
                !xt &&
                at.readyState === EventSource.CLOSED &&
                (catalogCount === 0 &&
                  X((nt) => nt || o.discoverTemporarilyUnavailable),
                Ia());
            }),
            at.addEventListener("progress", () => {}));
        }),
          Ce === z.current && ((loadMoreInFlight.current = false), le(false)));
      },
      [x, f, o],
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
        value = (F) => {
          if (F.price == null || F.price <= 0) return null;
          const rate = cachedCrossRate(F.currency || "", displayCurrency);
          return rate == null ? F.price : F.price * rate;
        },
        W = (F, de, Ne = 1) => {
          const a = value(F),
            b = value(de);
          if (a == null || b == null)
            return a == null ? (b == null ? 0 : 1) : -1;
          return Ne * (a - b);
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
      (c || storeView) &&
        jsx("div", {
          className: "page-heading deals-page-heading",
          style: { marginBottom: 0 },
          children: jsxs("div", {
            children: [
              (c || storeView) &&
                jsxs("button", {
                  type: "button",
                  className: "discover-back-button",
                  onClick: storeView ? () => setStoreView(null) : back,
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
                children: storeView
                  ? o.discoverStore
                  : o.discoverSearchResultsEyebrow,
              }),
              jsx("h1", {
                style: { margin: 0 },
                children: storeView
                  ? storeView.name
                  : o.discoverSearchResultsHeading(c),
              }),
            ],
          }),
        }),
      !c &&
        !storeView &&
        jsx(DiscoverHome, {
          onSearch: p,
          onStore: openStore,
          drops: K,
          dropImages: B,
          dropsLoading: ee,
          overview: xe,
          overviewNote: te,
          onOpen: S,
          onCompare: v,
          compareIds: U,
        }),
      (c || storeView) &&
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
                        de =
                          h.country ||
                          h.marketCode ||
                          (h.natural ? null : o.discoverStore);
                      return jsxs(
                        "article",
                        {
                          className: `deal-card search-card${h.price != null && h.price > 0 ? "" : " deal-card--no-price"}`,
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
                                    h.storeName
                                      ? jsx("span", { children: h.storeName })
                                      : null,
                                    h.storeName && de ? " \xB7 " : null,
                                    de ? jsx("span", { children: de }) : null,
                                    h.inStock === true || h.inStock === false
                                      ? [
                                          " \xB7 ",
                                          jsx("span", {
                                            className: "stock-state",
                                            children:
                                              h.inStock === true
                                                ? o.discoverInStock
                                                : o.discoverOutOfStock,
                                          }),
                                        ]
                                      : null,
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
                                          className:
                                            "deal-current-price deal-current-price--unavailable",
                                          children: o.discoverPriceUnavailable,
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
                                    (F ||
                                      (h.productUrl &&
                                        h.price > 0 &&
                                        h.currency)) &&
                                      jsx("button", {
                                        className: `button ${F && U.includes(F) ? "button--tonal" : "button--quiet"} button--small compare-text`,
                                        onClick: () => {
                                          if (F) {
                                            v(F);
                                            return;
                                          }
                                          if (
                                            !localStorage.getItem("pt-token")
                                          ) {
                                            N(h);
                                            return;
                                          }
                                          void apiFetch(
                                            "/v1/products/import-url",
                                            {
                                              method: "POST",
                                              body: JSON.stringify({
                                                url: h.productUrl,
                                              }),
                                            },
                                          )
                                            .then((imported) => {
                                              const pid = asUuid(
                                                imported?.productId || "",
                                              );
                                              if (!pid) return;
                                              Y((list) =>
                                                list.map((item) =>
                                                  item.productUrl ===
                                                  h.productUrl
                                                    ? {
                                                        ...item,
                                                        productId: pid,
                                                      }
                                                    : item,
                                                ),
                                              );
                                              v(pid);
                                            })
                                            .catch(() => {});
                                        },
                                        children:
                                          F && U.includes(F)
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
