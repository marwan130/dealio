import { useEffect, useRef, useState } from "react";
import { Dropdown } from "../../components/ui/Dropdown";
import {
  chartWindow,
  MAX_CHART_ZOOM,
  PriceChartZoomControls,
  useChartWheelZoom,
} from "../../components/ui/PriceChartZoom";
import { apiFetch } from "../../lib/api";
import {
  formatDateOnly,
  formatDisplayValue,
  formatShortDateOrDash,
} from "../../lib/format";
import { useLocale } from "../../lib/i18n-context";

interface Listing {
  listingId: string;
  storeName: string;
}

interface Observation {
  id: string | number;
  price: number;
  currencyCode: string;
  recordedAt: string;
  listingId: string;
  storeName: string;
}

const SERIES_COLORS = ["#ff6257", "#4d91d8", "#55a878", "#f28c38"];
const PAGE_SIZE = 200;

export function CompareHistoryChart({
  listings,
  currencyCode,
}: {
  listings: Listing[];
  currencyCode: string;
}) {
  const copy = useLocale();
  const [historyByListing, setHistoryByListing] = useState<
    Record<string, Observation[]>
  >({});
  const [hiddenListings, setHiddenListings] = useState<string[]>([]);
  const [period, setPeriod] = useState("30");
  const [loading, setLoading] = useState(false);
  const [sampled, setSampled] = useState(false);
  const [zoomState, setZoom] = useState(1);
  const plotRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    let active = true;
    setZoom(1);
    if (!listings.length) {
      setHistoryByListing({});
      setSampled(false);
      return;
    }

    setLoading(true);
    setSampled(false);
    const from =
      period === "all"
        ? undefined
        : new Date(Date.now() - Number(period) * 864e5).toISOString();

    Promise.all(
      listings.map(async (listing) => {
        const paramsFor = (page: number) => {
          const params = new URLSearchParams({
            Page: String(page),
            Size: String(PAGE_SIZE),
          });
          if (from) params.set("From", from);
          return params;
        };

        try {
          const first = await apiFetch(
            `/v1/price-history/by-listing/${listing.listingId}?${paramsFor(0)}`,
          );
          const pages = Math.ceil(first.totalElements / PAGE_SIZE);
          const selectedPages =
            pages > 1
              ? [...new Set([0, Math.floor((pages - 1) / 2), pages - 1])]
              : [0];
          const laterPages = await Promise.all(
            selectedPages
              .filter((page) => page > 0)
              .map((page) =>
                apiFetch(
                  `/v1/price-history/by-listing/${listing.listingId}?${paramsFor(page)}`,
                )
                  .then((result) => result.content)
                  .catch(() => []),
              ),
          );

          return {
            listingId: listing.listingId,
            sampled: pages > 3,
            observations: [first.content, ...laterPages]
              .flat()
              .filter((row) => row.currencyCode === currencyCode)
              .filter(
                (row, index, rows) =>
                  rows.findIndex((candidate) => candidate.id === row.id) ===
                  index,
              )
              .sort(
                (a, b) => +new Date(a.recordedAt) - +new Date(b.recordedAt),
              )
              .map((row) => ({
                ...row,
                listingId: listing.listingId,
                storeName: listing.storeName,
              })),
          };
        } catch {
          return {
            listingId: listing.listingId,
            sampled: false,
            observations: [],
          };
        }
      }),
    )
      .then((results) => {
        if (!active) return;
        setHistoryByListing(
          Object.fromEntries(
            results.map(({ listingId, observations }) => [
              listingId,
              observations,
            ]),
          ),
        );
        setSampled(results.some((result) => result.sampled));
      })
      .finally(() => active && setLoading(false));

    return () => {
      active = false;
    };
  }, [listings, period, currencyCode]);

  const visibleListings = listings.filter(
    (listing) => !hiddenListings.includes(listing.listingId),
  );
  const allRows = visibleListings
    .flatMap((listing) => historyByListing[listing.listingId] || [])
    .sort((a, b) => +new Date(a.recordedAt) - +new Date(b.recordedAt));
  const windowAt = (factor: number) => chartWindow(allRows, factor);
  const zoom =
    allRows.length < 2 || windowAt(zoomState).length >= 2 ? zoomState : 1;
  const rows = windowAt(zoom);
  const firstTime = rows.length ? +new Date(rows[0].recordedAt) : 0;
  const lastTime = rows.length
    ? +new Date(rows[rows.length - 1].recordedAt)
    : 0;
  const prices = rows.map((row) => row.price);
  const minimum = prices.length ? Math.min(...prices) : 0;
  const maximum = prices.length ? Math.max(...prices) : 0;
  const canZoomIn =
    zoom < MAX_CHART_ZOOM &&
    lastTime > firstTime &&
    windowAt(zoom * 2).length >= 2;

  useChartWheelZoom(plotRef, zoom, canZoomIn, setZoom, !loading && rows.length > 1);

  const x = (row: Observation) =>
    lastTime === firstTime
      ? 50
      : ((+new Date(row.recordedAt) - firstTime) / (lastTime - firstTime)) *
          94 +
        3;
  const y = (row: Observation) =>
    maximum === minimum
      ? 50
      : 92 - ((row.price - minimum) / (maximum - minimum)) * 84;
  const pathFor = (listingId: string) =>
    rows
      .filter((row) => row.listingId === listingId)
      .map((row, index) => `${index === 0 ? "M" : "L"} ${x(row)} ${y(row)}`)
      .join(" ");

  if (loading) {
    return <div className="skeleton-box compare-history-loading" />;
  }

  if (!rows.length) {
    return (
      <p className="dialog-help">
        {copy.compareHistoryUnavailable(currencyCode)}
      </p>
    );
  }

  return (
    <div className="compare-history">
      <div className="compare-history-head">
        <strong>
          {copy.compareHistoryHeading} · {currencyCode}
        </strong>
        <label>
          {copy.compareHistoryPeriod}
          <Dropdown
            className="filter-dropdown range-select"
            ariaLabel={copy.compareHistoryPeriod}
            placeholder={undefined}
            value={period}
            options={[
              { value: "30", label: copy.compareHistoryPeriod30 },
              { value: "90", label: copy.compareHistoryPeriod90 },
              { value: "365", label: copy.compareHistoryPeriod365 },
              { value: "all", label: copy.compareHistoryPeriodAll },
            ]}
            onChange={setPeriod}
          />
        </label>
      </div>

      {listings.length > 1 ? (
        <div
          className="history-store-controls"
          role="group"
          aria-label={copy.compareHistoryStores}
        >
          {listings.map((listing, index) => (
            <label key={listing.listingId}>
              <input
                type="checkbox"
                checked={!hiddenListings.includes(listing.listingId)}
                onChange={() =>
                  setHiddenListings((current) =>
                    current.includes(listing.listingId)
                      ? current.filter((id) => id !== listing.listingId)
                      : [...current, listing.listingId],
                  )
                }
              />
              <i className={`legend-dot legend-dot--${index % 4}`} />
              {listing.storeName}
            </label>
          ))}
        </div>
      ) : null}

      {sampled ? (
        <p className="dialog-help">{copy.compareHistorySampled}</p>
      ) : null}

      <div className="compare-history-tools">
        <PriceChartZoomControls
          zoom={zoom}
          canZoomIn={canZoomIn}
          onChange={setZoom}
        />
        <span>{copy.productChartWindow(rows.length, allRows.length)}</span>
      </div>

      <div className="compare-history-chart">
        <div className="compare-history-price-scale" aria-hidden="true">
          <span>{formatDisplayValue(maximum, currencyCode)}</span>
          <span>{formatDisplayValue((maximum + minimum) / 2, currencyCode)}</span>
          <span>{formatDisplayValue(minimum, currencyCode)}</span>
        </div>
        <div
          ref={plotRef}
          className="compare-history-plot"
          role="img"
          aria-label={copy.compareHistoryRange(
            formatShortDateOrDash(rows[0].recordedAt),
            formatShortDateOrDash(rows[rows.length - 1].recordedAt),
            currencyCode,
          )}
          title={copy.productChartZoom}
        >
          <svg viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden="true">
            {visibleListings.map((listing, index) => (
              <path
                key={listing.listingId}
                d={pathFor(listing.listingId)}
                fill="none"
                stroke={SERIES_COLORS[index % SERIES_COLORS.length]}
                strokeWidth="2"
                strokeLinecap="round"
                strokeLinejoin="round"
              />
            ))}
          </svg>
        </div>
        <div className="compare-history-dates" aria-hidden="true">
          <span>{formatDateOnly(rows[0].recordedAt)}</span>
          <span>{formatDateOnly(rows[rows.length - 1].recordedAt)}</span>
        </div>
      </div>
    </div>
  );
}
