// Side-effect module for the expressive motion layer in dealio-motion.css.
// It does three small jobs that CSS cannot do on its own:
//   1. restart the page entrance cascade when the shell swaps pages,
//   2. give the tapped nav icon its bounce,
//   3. bloom a short-lived ink ring from the pointer on interactive paper.
// Everything is skipped when the user asks for reduced motion.

const PAGE_ENTER_CLASS = "motion-page-enter";
const NAV_TAP_CLASS = "nav-tap";
const INK_CLASS = "ink-tap";

const INTERACTIVE_SELECTOR = [
  "button",
  "[role='button']",
  ".nav-item",
  ".home-cat-tile",
  ".home-card-media",
  ".home-deal-card",
  ".shelf-arrow",
  ".product-tab",
  ".compare-search-add",
  ".compare-add-tile",
  ".icon-button",
  ".text-button",
].join(",");

const reducedMotion = window.matchMedia("(prefers-reduced-motion: reduce)");

let pageObserver: MutationObserver | null = null;
let pageBootObserver: MutationObserver | null = null;
let currentPage: string | null = null;

function restartPageEntrance(page: HTMLElement) {
  page.classList.remove(PAGE_ENTER_CLASS);
  // Reading layout between removing and re-adding the class forces the
  // animations to start over instead of being ignored as unchanged.
  void page.offsetWidth;
  page.classList.add(PAGE_ENTER_CLASS);
}

function observePage(page: HTMLElement) {
  if (pageObserver) return;

  currentPage = page.dataset.page ?? "";
  restartPageEntrance(page);

  pageObserver = new MutationObserver((records) => {
    const nextPage = page.dataset.page ?? "";
    const pageChanged = nextPage !== currentPage;

    // Product-to-product navigation keeps data-page="product-detail", so
    // watch for a freshly mounted page root as a second entrance trigger.
    let rootChanged = false;
    if (!pageChanged) {
      for (const record of records) {
        for (const node of record.addedNodes) {
          if (
            node instanceof Element &&
            node.matches(".product-detail-page, .home-page")
          ) {
            rootChanged = true;
          }
        }
      }
    }

    if (!pageChanged && !rootChanged) return;
    currentPage = nextPage;
    restartPageEntrance(page);
  });

  pageObserver.observe(page, {
    attributes: true,
    attributeFilter: ["data-page"],
    childList: true,
  });
}

function connect() {
  if (reducedMotion.matches || pageObserver || pageBootObserver) return;

  const page = document.querySelector<HTMLElement>(".page-wrap");
  if (page) {
    observePage(page);
    return;
  }

  // The shell renders after this module loads, so wait for .page-wrap.
  pageBootObserver = new MutationObserver(() => {
    const found = document.querySelector<HTMLElement>(".page-wrap");
    if (!found) return;
    pageBootObserver?.disconnect();
    pageBootObserver = null;
    observePage(found);
  });
  pageBootObserver.observe(document.documentElement, {
    childList: true,
    subtree: true,
  });
}

function tapNav(item: HTMLElement) {
  item.classList.remove(NAV_TAP_CLASS);
  void item.offsetWidth;
  item.classList.add(NAV_TAP_CLASS);
  window.setTimeout(() => item.classList.remove(NAV_TAP_CLASS), 620);
}

function spawnInk(x: number, y: number, size: number) {
  const ring = document.createElement("span");
  ring.className = INK_CLASS;
  ring.setAttribute("aria-hidden", "true");
  ring.style.setProperty("--ink-x", `${x}px`);
  ring.style.setProperty("--ink-y", `${y}px`);
  ring.style.setProperty("--ink-size", `${size}px`);
  ring.addEventListener("animationend", () => ring.remove(), { once: true });
  document.body.append(ring);
  // Safety net if the animation never fires (background tab, etc.).
  window.setTimeout(() => ring.remove(), 900);
}

function onPointerDown(event: PointerEvent) {
  if (reducedMotion.matches || event.button !== 0 || !event.isPrimary) return;

  const target = event.target;
  if (!(target instanceof Element)) return;

  const host = target.closest<HTMLElement>(INTERACTIVE_SELECTOR);
  if (!host) return;
  if (host.matches(":disabled, [aria-disabled='true']")) return;

  const rect = host.getBoundingClientRect();
  const size = Math.round(
    Math.min(96, Math.max(34, Math.min(rect.width, rect.height) * 0.95)),
  );

  spawnInk(event.clientX, event.clientY, size);

  if (host.classList.contains("nav-item")) tapNav(host);
}

reducedMotion.addEventListener("change", () => {
  if (reducedMotion.matches) {
    pageObserver?.disconnect();
    pageObserver = null;
    pageBootObserver?.disconnect();
    pageBootObserver = null;
    currentPage = null;
    document
      .querySelector<HTMLElement>(".page-wrap")
      ?.classList.remove(PAGE_ENTER_CLASS);
    return;
  }
  connect();
});

document.addEventListener("pointerdown", onPointerDown, { passive: true });

if (document.readyState === "loading") {
  document.addEventListener("DOMContentLoaded", connect, { once: true });
} else {
  connect();
}
