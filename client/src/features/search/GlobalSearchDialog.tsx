// @ts-nocheck
import { API_BASE_URL, apiFetch } from "../../lib/api";
import { Icon } from "../../components/ui/Icon";
import { LoadingIndicator } from "../../components/ui/LoadingIndicator";
import { Price } from "../../components/ui/Price";
import { ProductImage } from "../../components/ui/ProductImage";
import { jsx, jsxs } from "react/jsx-runtime";
import { normalizeProductUrl } from "../../lib/api";
import { useEffect, useRef, useState } from "react";
import { useLocale } from "../../lib/i18n-context";

export function GlobalSearchDialog({
  market: c,
  categoryId: f,
  onClose: x,
  onSearch: d,
  onSelect: p,
  addMode = false,
  busy = false,
}) {
  const N = useLocale(),
    [v, U] = useState(""),
    [S, o] = useState([]),
    [A, Y] = useState(false),
    [w, le] = useState(-1),
    ae = useRef(null);
  useEffect(() => {
    const O = v.trim();
    if (
      (ae.current?.close(),
      (ae.current = null),
      o([]),
      le(-1),
      O.length < 2 || /^https?:\/\//i.test(O))
    ) {
      Y(false);
      return;
    }
    let z = true,
      $ = null;
    const _ = `dealio-global-search:v2:${O.toLowerCase()}:${c || "all"}:${f || "all"}`,
      M = window.setTimeout(
        async () => {
          Y(true);
          // Catalog-first suggestions: the fuzzy lexical pass understands
          // misspellings ("ipjone") and answers in milliseconds. The live store
          // stream below still runs for the add-product flow, where the shopper
          // needs every store offer, not only the products already in the catalog.
          try {
            const nl = new URLSearchParams({
              q: O,
              limit: "12",
              ...(c ? { market: c } : {}),
              ...(f ? { categoryId: f } : {}),
            });
            const nlData = await apiFetch(`/v1/products/natural-search?${nl}`);
            if (!z) return;
            const nlCards = (nlData?.content || [])
              .filter((item) => item?.productId && item?.name)
              .map((item) => ({
                productId: item.productId,
                name: item.name,
                price: item.lowestPrice,
                currency: item.currency || item.currencyCode,
                storeName: N.dashFeedStores(item.storeCount || 1),
                imageUrl: item.primaryImage,
                productUrl: "",
              }));
            if (nlCards.length > 0) {
              o(nlCards);
              // The add-product flow keeps searching live stores so the shopper
              // can pick an offer the catalog does not track yet.
              if (!addMode) {
                Y(false);
                return;
              }
            }
          } catch (error) {
            console.warn(
              "Catalog suggestions unavailable, falling back to live search",
              error,
            );
          }
          if (!z) return;
          const X = new URLSearchParams({
              Query: O,
              ...(c ? { Market: c } : {}),
              ...(f ? { CategoryId: f } : {}),
            }),
            G = sessionStorage.getItem(_);
          (G && X.set("sessionId", G),
            ($ = new EventSource(
              `${API_BASE_URL}/v1/products/search/stream?${X}`,
            )),
            (ae.current = $));
          const Z = (xe) => {
              try {
                const je = JSON.parse(xe.data);
                je.sessionId && sessionStorage.setItem(_, je.sessionId);
              } catch (error) {
                console.warn(
                  "Unreadable search progress event, the session id was not stored",
                  error,
                );
              }
            },
            re = () => {
              z &&
                ($?.close(), ae.current === $ && (ae.current = null), Y(false));
            };
          ($.addEventListener("progress", Z),
            $.addEventListener("candidate", (xe) => {
              if (z)
                try {
                  const je = JSON.parse(xe.data);
                  Z(xe);
                  const te = je.payload;
                  o((be) => {
                    const he = te.productUrl
                        ? normalizeProductUrl(te.productUrl)
                        : "",
                      byProduct = te.productId
                        ? be.findIndex((H) => H.productId === te.productId)
                        : -1,
                      byUrl = he
                        ? be.findIndex(
                            (H) =>
                              H.productUrl &&
                              normalizeProductUrl(H.productUrl) === he,
                          )
                        : -1,
                      ne = byProduct >= 0 ? byProduct : byUrl;
                    if (ne < 0) return [...be, te];
                    const T = [...be];
                    T[ne] = {
                      ...be[ne],
                      ...te,
                      imageUrl: te.imageUrl || be[ne].imageUrl,
                      price: te.price && te.price > 0 ? te.price : be[ne].price,
                      currency: te.currency || be[ne].currency,
                      isVerified: be[ne].isVerified || te.isVerified,
                    };
                    if (byProduct >= 0 && byUrl >= 0 && byProduct !== byUrl) {
                      T.splice(byUrl, 1);
                    }
                    return T;
                  });
                } catch (error) {
                  console.warn(
                    "Unreadable search candidate event, that candidate was dropped",
                    error,
                  );
                }
            }),
            $.addEventListener("completed", (xe) => {
              (Z(xe), sessionStorage.removeItem(_), re());
            }),
            $.addEventListener("failed", (xe) => {
              (Z(xe), sessionStorage.removeItem(_), re());
            }),
            ($.onerror = () => {
              $?.readyState === EventSource.CLOSED && re();
            }));
        },
        addMode ? 500 : 80,
      );
    return () => {
      ((z = false),
        window.clearTimeout(M),
        $?.close(),
        ae.current === $ && (ae.current = null));
    };
  }, [v, c, f, addMode]);
  const se = (O) => {
      O.preventDefault();
      // In the add-product flow the live suggestions already search as the
      // shopper types, so Enter must not navigate away from the dialog.
      // Pasted product URLs still go through the normal import path.
      if (addMode && !/^https?:\/\//i.test(v.trim())) return;
      v.trim() && d(v.trim());
    },
    ie = async (O) => {
      if (busy || (addMode && !(O.price > 0))) return;
      const selected = await p(O);
      if (selected !== false) x();
    };
  return jsx("div", {
    className: "scrim scrim--search",
    role: "presentation",
    onMouseDown: (O) => {
      O.target === O.currentTarget && x();
    },
    children: jsxs("form", {
      className: "search-overlay",
      onSubmit: se,
      role: "dialog",
      "aria-modal": "true",
      "aria-label": N.globalSearchLabel,
      children: [
        jsxs("div", {
          className: "search-entry",
          children: [
            jsx(Icon, { name: "search" }),
            jsx("input", {
              autoFocus: true,
              value: v,
              onChange: (O) => {
                (U(O.target.value), le(-1));
              },
              onKeyDown: (O) => {
                O.key === "ArrowDown" && S.length
                  ? (O.preventDefault(), le((z) => (z + 1) % S.length))
                  : O.key === "ArrowUp" && S.length
                    ? (O.preventDefault(),
                      le((z) => (z <= 0 ? S.length - 1 : z - 1)))
                    : O.key === "Enter" &&
                      w >= 0 &&
                      S[w] &&
                      (O.preventDefault(), ie(S[w]));
              },
              placeholder: N.globalSearchPlaceholder,
              "aria-label": N.globalSearchLabel,
              role: "combobox",
              "aria-autocomplete": "list",
              "aria-expanded": S.length > 0,
              "aria-controls": "global-search-suggestions",
              "aria-activedescendant":
                w >= 0 ? `global-search-suggestion-${w}` : void 0,
            }),
            jsx("kbd", { "aria-hidden": "true", children: "ESC" }),
          ],
        }),
        A &&
          jsx(LoadingIndicator, {
            className: "search-loading-indicator--inline",
            label: N.discoverSearching,
          }),
        busy &&
          jsx(LoadingIndicator, {
            className: "search-loading-indicator--inline",
            label: N.productDetailsLoading,
          }),
        S.length > 0 &&
          jsx("ul", {
            className: `search-suggestions ${addMode ? "search-suggestions--collection" : ""}`,
            id: "global-search-suggestions",
            role: "listbox",
            children: S.map((O, z) =>
              jsx(
                "li",
                {
                  children: jsxs("button", {
                    id: `global-search-suggestion-${z}`,
                    type: "button",
                    role: "option",
                    disabled: busy || (addMode && !(O.price > 0)),
                    "aria-selected": w === z,
                    onMouseEnter: () => le(z),
                    onClick: () => ie(O),
                    children: [
                      jsx(ProductImage, {
                        source: O.imageUrl,
                        baseUrl: O.productUrl,
                        alt: "",
                      }),
                      jsxs("span", {
                        children: [
                          jsx("strong", { children: O.name }),
                          jsxs("small", { children: [O.storeName] }),
                        ],
                      }),
                      jsx("b", {
                        children: jsx(Price, {
                          amount: O.price,
                          currencyCode: O.currency,
                        }),
                      }),
                      addMode &&
                        jsx("span", {
                          className: "search-result-add",
                          children:
                            O.price > 0
                              ? N.myProductsAddProduct
                              : N.discoverPriceUnavailable,
                        }),
                    ],
                  }),
                },
                `${O.productUrl}-${z}`,
              ),
            ),
          }),
        jsx("button", {
          className: "sr-only",
          type: "submit",
          children: N.globalSearchLabel,
        }),
      ],
    }),
  });
}
