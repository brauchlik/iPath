<script setup lang="ts">
import OpenSeadragon from 'openseadragon';
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { apiUrl, fetchAuthorized, fetchObjectUrl, transport } from '../api/transport';
import { adoptPicture, heldPicture, pictureShown } from '../content/pictureHold';
import ViewerState from './ViewerState.vue';
import type { SlideSource } from '../content/slideSource';
import { imageRectFromRegion, regionFromImageRect, thumbnailFromCanvas, validRegion, type Region, type Rect } from '../content/viewRegion';

// The one OpenSeadragon viewer (V1a), in the image view and in the focus view: an image as one picture, a .dzi.zip through
// its descriptor, a pyramid TIFF / SVS through the GeoTIFF tile source (range requests on the stored file, no conversion).
// Wheel, double-click and pinch zoom; + − ⤢ zoom too. Its own keyboard handling is off, so ← → u Esc c f stay the page's.
// data-zoomed tells the page's swipe to leave a stroke to panning while the picture is zoomed in.
// Room use (CR1): `view` is the shared view to show (centre in viewport units, zoom relative to the fit zoom), `pointer` the presenter's
// pointer, an arrow set on the slide (POINTER2, as in iPath.NET): an overlay in viewport units, so it keeps its spot on the slide while anyone
// pans or zooms. Only the presenter (`reporting`) drags it; `viewchange` and `pointermove` report the presenter's own view and drag. Without
// them the viewer is as before.
// A comment's view (VIEW1): `region` is the area to show (fractions of the image, applied when the slide opens and when it changes, then the
// person pans and zooms freely); currentRegion() and captureThumbnail() give the area on screen and a picture of it for the comment box.
// Loading and failing (MOB7): whenever a different source is opened the old picture goes at once (the viewer is closed, the stage is empty), a calm
// "loading" state shows until the first tiles are in (`shown`, data-shown), and a file that cannot be opened, or whose first tiles do not arrive, shows a short
// text with a "Try again" button instead of an empty stage. Nothing is polled: OpenSeadragon's own open, open-failed, tile-loaded and tile-load-failed say it.
export interface SharedView { x: number; y: number; zoom: number }
export interface SharedPointer { x: number; y: number; visible: boolean }
const props = defineProps<{ source: SlideSource; label: string; view?: SharedView | null; pointer?: SharedPointer | null; reporting?: boolean; region?: Region | null }>();
const emit = defineEmits<{ zoomed: [zoomed: boolean]; shown: []; aspect: [width: number, height: number]; viewchange: [view: SharedView]; pointermove: [pointer: SharedPointer] }>();
const { t } = useI18n();

const host = ref<HTMLElement | null>(null);
// Two kinds of failing: the file itself cannot be opened (the picture or descriptor fetch, open-failed: it stays failed until the next open or a retry) and tiles
// that fail before any was shown (a later tile that arrives clears that one: a single failing tile must not fail a slide that otherwise loads).
const openFailed = ref(false);
const tilesFailed = ref(false);
const failed = computed(() => openFailed.value || tilesFailed.value);
const zoomed = ref(false);
const opened = ref(false);
// The words of the loading state for a screen reader. The live region is in the page from the start and only its text changes (a region that is created together
// with its text is not announced by many screen readers): set when a picture starts to load, emptied when it is shown.
const announced = ref('');
// The first tiles of the open picture are in (and drawn on the next frame).
const shown = ref(false);
let viewer: OpenSeadragon.Viewer | null = null;
let opening = 0;
let geoTiffReady = false;
// A single picture behind the device token: OpenSeadragon loads a plain image through <img>, which cannot send the header, so the app fetches it
// with the header and hands the viewer an object URL (revoked when the picture is replaced or the viewer goes).
let objectUrl: string | null = null;
// The address the object URL was fetched from, and whether the picture holder owns it (a preloaded neighbour: it is not ours to revoke).
let objectFrom: string | null = null;
let objectHeld = false;

function releaseObjectUrl() {
  if (objectUrl && !objectHeld && !(objectFrom && adoptPicture(objectFrom, objectUrl))) URL.revokeObjectURL(objectUrl);
  objectUrl = null;
  objectFrom = null;
  objectHeld = false;
}

async function geoTiffSource(url: string) {
  if (!geoTiffReady) {
    const { enableGeoTIFFTileSource } = await import('geotiff-tilesource');
    enableGeoTIFFTileSource(OpenSeadragon);
    geoTiffReady = true;
  }

  const plugin = (OpenSeadragon as unknown as { GeoTIFFTileSource: { getAllTileSources: (url: string, options: object) => Promise<unknown[]> } }).GeoTIFFTileSource;
  const { bearer, headers } = transport();
  // The pyramid file is read with range requests; behind the device token every one of them carries the header.
  const sources = await plugin.getAllTileSources(url, bearer ? { GeoTIFFOptions: { headers: headers() } } : {});
  if (sources.length === 0) throw new Error('No image in the file');
  return sources[0];
}

// The app: the tiles' address is fixed here from the file's own address, never taken from the descriptor (the server writes a root-relative Url
// there, which inside the app would point at the app's own origin), and the cache key of a tile never holds the request headers (the token).
async function dziSource(path: string) {
  const xml = new DOMParser().parseFromString(await (await fetchAuthorized(path)).text(), 'application/xml');
  const image = xml.documentElement;
  const size = image.getElementsByTagName('Size')[0];
  const width = Number(size?.getAttribute('Width'));
  const height = Number(size?.getAttribute('Height'));
  const tileSize = Number(image.getAttribute('TileSize'));
  const overlap = Number(image.getAttribute('Overlap') ?? 0);
  const format = image.getAttribute('Format') ?? '';
  if (![width, height, tileSize].every((n) => Number.isFinite(n) && n > 0) || !Number.isFinite(overlap) || !/^[a-z0-9]{2,5}$/i.test(format)) throw new Error('Not a DZI descriptor');
  const tiles = new OpenSeadragon.DziTileSource(width, height, tileSize, overlap, `${apiUrl(path)}_files/`, format);
  tiles.getTileHashKey = (level, x, y, url) => `${level}/${x}/${y}/${String(url)}`;
  return tiles;
}

async function open(source: SlideSource) {
  const mine = ++opening;
  releaseObjectUrl();
  openFailed.value = false;
  tilesFailed.value = false;
  opened.value = false;
  shown.value = false;
  announced.value = t('shell.viewer.loading');
  // The old picture must not stay on screen while the new one loads: closing empties the stage at once.
  // Closing does not clear the last frame from the canvas (OpenSeadragon does not redraw while it is opening, and with no request to wait for it
  // opens in the same tick): the stage is hidden until the first tiles are in (`.osd.waiting`), whatever the canvas still holds.
  viewer?.close();
  setZoomed(false);
  try {
    const url = apiUrl(source.url);
    let imageUrl = url;
    if (source.kind === 'image' && transport().bearer) {
      // A neighbour preloaded by the full-screen view is taken as it is (its object URL belongs to the holder); anything else is fetched here.
      const preloaded = heldPicture(source.url);
      let fetched: string | null = null;
      if (preloaded) fetched = await preloaded.catch(() => null);
      const fromHolder = fetched !== null;
      fetched ??= await fetchObjectUrl(source.url);
      if (mine !== opening) {
        if (!fromHolder) URL.revokeObjectURL(fetched);
        return;
      }

      releaseObjectUrl();
      objectUrl = fetched;
      objectFrom = source.url;
      objectHeld = fromHolder;
      imageUrl = fetched;
    }

    const tileSource = source.kind === 'tiff' ? await geoTiffSource(url)
      : source.kind === 'dzi' ? (transport().bearer ? await dziSource(source.url) : url)
        : { type: 'image', url: imageUrl };
    if (mine === opening && viewer) viewer.open(tileSource as OpenSeadragon.TileSourceSpecifier);
  } catch {
    if (mine === opening) openFailed.value = true;
  }
}

function setZoomed(value: boolean) {
  if (zoomed.value === value) return;
  zoomed.value = value;
  emit('zoomed', value);
}

let applying = false;
let arrow: HTMLElement | null = null;
let arrowShown = false;
let dragging = false;
let droppedAt = Number.NEGATIVE_INFINITY;
const SETTLE_MS = 600;

function applyView(view: SharedView | null | undefined) {
  if (!viewer || !viewer.viewport || !view || !opened.value) return;
  applying = true;
  viewer.viewport.zoomTo(view.zoom * viewer.viewport.getHomeZoom(), undefined, true);
  viewer.viewport.panTo(new OpenSeadragon.Point(view.x, view.y), true);
  viewer.viewport.applyConstraints(true);
  applying = false;
}

function reportView() {
  if (!props.reporting || applying || !viewer || !viewer.viewport) return;
  const c = viewer.viewport.getCenter();
  emit('viewchange', { x: c.x, y: c.y, zoom: viewer.viewport.getZoom() / viewer.viewport.getHomeZoom() });
}

function ensureArrow() {
  if (arrow) return arrow;
  const el = document.createElement('div');
  el.className = 'roompointer';
  el.setAttribute('data-testid', 'room-pointer');
  el.innerHTML = '<svg width="40" height="40" viewBox="0 0 40 40" fill="none" aria-hidden="true" focusable="false"><path d="M0 0L30 15L15 17.5L12.5 30L0 0Z" fill="#ffeb3b" stroke="black" stroke-width="2.5" stroke-linejoin="round"/></svg>';
  el.addEventListener('pointerdown', (e) => {
    if (!props.reporting) return;
    e.stopPropagation();
    e.preventDefault();
    dragging = true;
    el.setPointerCapture(e.pointerId);
  });
  el.addEventListener('pointermove', (e) => {
    if (!dragging || !viewer) return;
    e.stopPropagation();
    const at = dragPoint(e);
    viewer.updateOverlay(el, at, OpenSeadragon.Placement.TOP_LEFT);
    emit('pointermove', { x: at.x, y: at.y, visible: true });
  });
  const drop = (e: PointerEvent) => {
    if (!dragging || !viewer) return;
    dragging = false;
    droppedAt = Date.now();
    if (el.hasPointerCapture(e.pointerId)) el.releasePointerCapture(e.pointerId);
    const at = dragPoint(e);
    emit('pointermove', { x: at.x, y: at.y, visible: true });
  };
  el.addEventListener('pointerup', drop);
  el.addEventListener('pointercancel', drop);
  arrow = el;
  return el;
}

function dragPoint(e: PointerEvent) {
  const rect = (viewer as OpenSeadragon.Viewer).element.getBoundingClientRect();
  return (viewer as OpenSeadragon.Viewer).viewport.viewerElementToViewportCoordinates(new OpenSeadragon.Point(e.clientX - rect.left, e.clientY - rect.top));
}

function showPointer(pointer: SharedPointer | null | undefined) {
  if (!viewer || !opened.value) return;
  const el = ensureArrow();
  el.dataset.draggable = props.reporting ? 'true' : 'false';
  el.style.cursor = props.reporting ? 'grab' : 'default';
  if (!pointer?.visible) {
    if (arrowShown) viewer.removeOverlay(el);
    arrowShown = false;
    dragging = false;
    return;
  }

  // The presenter's own echo may trail the drag: it must not pull the arrow back.
  if (arrowShown && props.reporting && (dragging || Date.now() - droppedAt < SETTLE_MS)) return;
  const at = new OpenSeadragon.Point(pointer.x, pointer.y);
  if (arrowShown) {
    viewer.updateOverlay(el, at, OpenSeadragon.Placement.TOP_LEFT);
  } else {
    viewer.addOverlay(el, at, OpenSeadragon.Placement.TOP_LEFT);
    arrowShown = true;
  }
}

// The area applied from `region` and not yet moved by the person (any gesture or button of the viewer lets go of it). While held, a change of the box's shape
// (the page gives the box the picture's shape once the picture is known; a phone is turned) fits the area again instead of showing more or less than was saved.
let heldRegion: Region | null = null;
const letGoOfRegion = () => (heldRegion = null);

function applyRegion(region: Region | null | undefined) {
  if (!validRegion(region)) heldRegion = null;
  const item = viewer?.world.getItemAt(0);
  if (!viewer || !viewer.viewport || !item || !opened.value || !validRegion(region)) return;
  heldRegion = region;
  const rect = imageRectFromRegion(region, item.getContentSize());
  applying = true;
  viewer.viewport.fitBounds(item.imageToViewportRectangle(rect.x, rect.y, rect.width, rect.height), true);
  viewer.viewport.applyConstraints(true);
  applying = false;
}

// The area of the image on screen, as fractions of the image, clipped to it; null while no slide is open.
function currentRegion(): Region | null {
  const item = viewer?.world.getItemAt(0);
  if (!viewer || !viewer.viewport || !item || !opened.value) return null;
  const r = item.viewportToImageRectangle(viewer.viewport.getBounds(true));
  return regionFromImageRect({ x: r.x, y: r.y, width: r.width, height: r.height }, item.getContentSize());
}

// What the viewer shows of that area as a small JPEG (base64), or null when the canvas cannot be read: never throws.
function captureThumbnail(): string | null {
  try {
    const item = viewer?.world.getItemAt(0);
    const region = currentRegion();
    const canvas = (viewer?.drawer?.canvas as HTMLCanvasElement | undefined) ?? viewer?.canvas?.querySelector('canvas');
    if (!viewer || !viewer.viewport || !item || !region || !canvas) return null;
    const size = item.getContentSize();
    const rect = imageRectFromRegion(region, size);
    const onScreen = viewer.viewport.viewportToViewerElementRectangle(item.imageToViewportRectangle(rect.x, rect.y, rect.width, rect.height));
    const container = viewer.viewport.getContainerSize();
    const scale = container.x > 0 ? canvas.width / container.x : 1;
    const crop: Rect = { x: onScreen.x * scale, y: onScreen.y * scale, width: onScreen.width * scale, height: onScreen.height * scale };
    return thumbnailFromCanvas(canvas, crop);
  } catch {
    return null;
  }
}

function centre() {
  const c = viewer?.viewport?.getCenter();
  return c ? { x: c.x, y: c.y } : null;
}

defineExpose({ centre, currentRegion, captureThumbnail });

function measure() {
  if (!viewer || !viewer.viewport) return;
  setZoomed(viewer.viewport.getZoom() > viewer.viewport.getHomeZoom() * 1.05);
}

onMounted(() => {
  viewer = OpenSeadragon({
    element: host.value as HTMLElement,
    showNavigationControl: false,
    keyboardNavEnabled: false,
    // The app (device token): descriptor, tiles and pictures are fetched with the Authorization header, never with the token in an address.
    ...(transport().bearer
      ? { ajaxWithCredentials: false, loadTilesWithAjax: true, ajaxHeaders: transport().headers() }
      : { ajaxWithCredentials: true }),
    gestureSettingsMouse: { clickToZoom: false, dblClickToZoom: true },
    // A finger: drag pans, two fingers pinch, a double tap zooms (a single tap does nothing); the page's own scrolling is off on the canvas (touch-action).
    gestureSettingsTouch: { dragToPan: true, pinchToZoom: true, clickToZoom: false, dblClickToZoom: true, flickEnabled: true, pinchRotate: false },
    maxZoomPixelRatio: 2,
    visibilityRatio: 0.6,
  });
  // A picture that is fitted stays fitted when the viewer is resized (a phone rotated, a window resized), a zoomed one keeps centre and zoom
  // (OpenSeadragon's own resize handling). The flag follows the zoom events, except while a resize is being handled. OpenSeadragon raises
  // `resize` before it has finished (its own zoomTo comes after), so the re-fit waits for the end of that frame (`update-viewport`).
  let fitted = true;
  let resizing = false;
  viewer.addHandler('zoom', () => {
    measure();
    if (!resizing && viewer?.viewport) fitted = viewer.viewport.getZoom() <= viewer.viewport.getHomeZoom() * 1.02;
  });
  viewer.addHandler('resize', () => {
    if (!opened.value || resizing) return;
    resizing = true;
    const refit = fitted && !props.view;
    const area = heldRegion;
    viewer?.addOnceHandler('update-viewport', () => {
      resizing = false;
      if (area && heldRegion === area) applyRegion(area);
      else if (refit) viewer?.viewport?.goHome(true);
    });
  });
  viewer.addHandler('animation-finish', reportView);
  viewer.addHandler('canvas-drag', reportView);
  viewer.addHandler('canvas-scroll', reportView);
  for (const gesture of ['canvas-drag', 'canvas-scroll', 'canvas-pinch', 'canvas-double-click', 'canvas-key'] as const) viewer.addHandler(gesture, letGoOfRegion);
  viewer.addHandler('open', () => {
    opened.value = true;
    fitted = true;
    arrowShown = false;
    applyView(props.view);
    applyRegion(props.region);
    showPointer(props.pointer);
    const size = viewer?.world.getItemAt(0)?.getContentSize();
    if (size && size.x > 0 && size.y > 0) emit('aspect', size.x, size.y);
  });
  viewer.addHandler('open-failed', () => {
    openFailed.value = true;
  });
  // The first tile that is in memory is drawn on the next frame: that is "shown". OpenSeadragon raises the tile events for every tiled image, also for one that was
  // closed a moment ago (its requests are still on their way): only an event of the picture that is open now counts, never one of the picture before.
  const isCurrent = (event: { tiledImage?: unknown }) => opened.value && event.tiledImage !== undefined && event.tiledImage === viewer?.world.getItemAt(0);
  viewer.addHandler('tile-loaded', (event) => {
    if (!isCurrent(event) || shown.value) return;
    tilesFailed.value = false;
    requestAnimationFrame(() => {
      if (!opened.value || shown.value || openFailed.value || tilesFailed.value) return;
      shown.value = true;
      announced.value = '';
      // A picture that was loaded ahead of time is stored in the offline copy only now that it is on screen.
      if (objectHeld && objectFrom) pictureShown(objectFrom);
      emit('shown');
    });
  });
  // A tile that fails before any was shown says the picture may not come; a tile that arrives afterwards takes that back.
  viewer.addHandler('tile-load-failed', (event) => {
    if (isCurrent(event) && !shown.value) tilesFailed.value = true;
  });
  void open(props.source);
});

watch(() => `${props.source.kind}|${props.source.url}`, () => void open(props.source));
watch(() => props.view, (view) => { if (!props.reporting) applyView(view); }, { deep: true });
// By value: a reloaded case hands over a new object with the same numbers, which must not pull the view back.
watch(() => (props.region ? [props.region.x, props.region.y, props.region.width, props.region.height].join('|') : ''), () => applyRegion(props.region));
watch(() => props.pointer, showPointer, { deep: true });
watch(() => props.reporting, () => showPointer(props.pointer));

onBeforeUnmount(() => {
  opening++;
  viewer?.destroy();
  viewer = null;
  releaseObjectUrl();
});

function retry() {
  void open(props.source);
}

const zoomBy = (factor: number) => {
  letGoOfRegion();
  viewer?.viewport.zoomBy(factor);
};
const fitAll = () => {
  letGoOfRegion();
  viewer?.viewport.goHome();
};
</script>

<template>
  <div
    class="osdwrap" data-testid="slide-viewer" :data-zoomed="zoomed ? 'true' : 'false'" :data-opened="opened ? 'true' : 'false'"
    :data-shown="shown ? 'true' : 'false'" :data-state="failed ? 'failed' : shown ? 'ready' : 'loading'"
  >
    <div ref="host" class="osd" :class="{ waiting: !shown }" role="img" :aria-label="label" />
    <span class="sr-only" role="status" aria-live="polite" data-testid="viewer-status">{{ failed ? '' : announced }}</span>
    <ViewerState v-if="failed || !shown" :state="failed ? 'failed' : 'loading'" @retry="retry" />
    <div class="zctl">
      <button type="button" :title="t('shell.viewer.zoomIn')" :aria-label="t('shell.viewer.zoomIn')" data-testid="zoom-in" @click="zoomBy(1.6)">+</button>
      <button type="button" :title="t('shell.viewer.zoomOut')" :aria-label="t('shell.viewer.zoomOut')" data-testid="zoom-out" @click="zoomBy(1 / 1.6)">−</button>
      <button type="button" :title="t('shell.viewer.fit')" :aria-label="t('shell.viewer.fit')" data-testid="zoom-fit" @click="fitAll">⤢</button>
    </div>
  </div>
</template>
