import {
  useEffect,
  useRef,
  type Dispatch,
  type RefObject,
  type SetStateAction,
} from "react";
import { Icon } from "./Icon";
import { useLocale } from "../../lib/i18n-context";
import "./price-chart-zoom.css";

export const MAX_CHART_ZOOM = 8;

export function chartWindow<T extends { recordedAt: string }>(
  rows: T[],
  factor: number,
) {
  if (factor <= 1 || rows.length < 2) return rows;
  const first = +new Date(rows[0].recordedAt);
  const last = +new Date(rows[rows.length - 1].recordedAt);
  const threshold = last - (last - first) / factor;
  const window = rows.filter((row) => +new Date(row.recordedAt) >= threshold);
  return window.length >= 2 ? window : [];
}

export function useChartWheelZoom<T extends HTMLElement>(
  ref: RefObject<T | null>,
  zoom: number,
  canZoomIn: boolean,
  setZoom: Dispatch<SetStateAction<number>>,
  enabled: boolean,
) {
  const state = useRef({ zoom, canZoomIn });
  const lastStep = useRef(0);
  state.current = { zoom, canZoomIn };

  useEffect(() => {
    if (!enabled) return;
    const element = ref.current;
    if (!element) return;

    const onWheel = (event: WheelEvent) => {
      if (Math.abs(event.deltaY) < 4) return;
      const zoomingIn = event.deltaY < 0;
      const current = state.current;
      if (zoomingIn ? !current.canZoomIn : current.zoom <= 1) return;

      event.preventDefault();
      const now = performance.now();
      if (now - lastStep.current < 120) return;
      lastStep.current = now;
      setZoom((value) =>
        zoomingIn
          ? Math.min(MAX_CHART_ZOOM, value * 2)
          : Math.max(1, value / 2),
      );
    };

    element.addEventListener("wheel", onWheel, { passive: false });
    return () => element.removeEventListener("wheel", onWheel);
  }, [enabled, ref, setZoom]);
}

export function PriceChartZoomControls({
  zoom,
  canZoomIn,
  onChange,
}: {
  zoom: number;
  canZoomIn: boolean;
  onChange: Dispatch<SetStateAction<number>>;
}) {
  const copy = useLocale();

  return (
    <div className="chart-zoom" role="group" aria-label={copy.productChartZoom}>
      <button
        type="button"
        className="chart-zoom-btn"
        aria-label={copy.productChartZoomOut}
        title={copy.productChartZoomOut}
        disabled={zoom <= 1}
        onClick={() => onChange((value) => Math.max(1, value / 2))}
      >
        <Icon name="minus" />
      </button>
      <span className="chart-zoom-value" aria-live="polite">
        {zoom}×
      </span>
      <button
        type="button"
        className="chart-zoom-btn"
        aria-label={copy.productChartZoomIn}
        title={copy.productChartZoomIn}
        disabled={!canZoomIn}
        onClick={() =>
          onChange((value) => Math.min(MAX_CHART_ZOOM, value * 2))
        }
      >
        <Icon name="plus" />
      </button>
    </div>
  );
}
