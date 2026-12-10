<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { createCaseFolder, removeCaseFolder, removeCaseImage, removeCaseImageOnLeave, reorderCaseImages, uploadCaseImage } from '../api/content';
import type { CaseImage } from '../api/types';
import { errorMessageKey } from '../account/errorMessages';
import { applyOrder, moveItem, orderIds } from '../content/imageOrder';
import FileIcon from './FileIcon.vue';
import Icon from './Icon.vue';
import SortableTiles from './SortableTiles.vue';

// The case gallery in edit mode (titleLine: mockup 22) and the wizard's uploader (mockup 07): the same sortable tiles.
// Each file is its own request; a finished upload joins the end of the finished ones. Sorting never waits for an upload:
// the order changes at once and one saver keeps at most one order request in flight, sending the current order again if
// it changed meanwhile. The server wants the whole current set, so an upload that landed in between answers
// Case.ImagesChanged (or a concurrency conflict when both save the case at once); only then the saver waits for that upload and sends again. the remove button deletes after a short undo window in
// this page (images have no soft delete); until the request is sent the file is still on the server, so it stays in the order. Deletes go out one at a time in the order removed
// (each saves the case; the undo window belongs to the last one), and a failed one is listed with its reason and its tile comes back.
// C4b: `folderId` makes it the editor of one folder (upload and order go there). `folders` are the level's folders, shown after
// the files as tiles that are not sortable (the server keeps folders in their places); "+ Folder" adds one at the end of the root,
// named in place (Enter keeps it, Esc cancels), and the remove button removes an empty one with the same undo window.
interface Item {
  key: string;
  name: string;
  image: CaseImage | null;
  progress: number;
  errorKey: string | null;
  preview: string | null;
}

const undoMilliseconds = 6000;
interface FolderTile {
  key: string;
  id: string | null;
  name: string;
  count: number;
  editing: boolean;
}

const props = defineProps<{ caseId: string; images: readonly CaseImage[]; titleLine?: boolean; headingId?: string; folderId?: string | null; folders?: readonly { id: string; title: string; itemCount: number }[] }>();
const emit = defineEmits<{ changed: [images: CaseImage[]]; stale: []; done: [] }>();
const { t } = useI18n();

const items = ref<Item[]>(props.images.map((image) => ({ key: image.id, name: image.originalFileName, image, progress: 1, errorKey: null, preview: null })));
const folderTiles = ref<FolderTile[]>((props.folders ?? []).map((folder) => ({ key: folder.id, id: folder.id, name: folder.title, count: folder.itemCount, editing: false })));
const line = ref<{ text: string; ok?: boolean }>({ text: '' });
const undoName = ref<string | null>(null);
const failureKey = ref('');
const finishing = ref(false);
const photos = ref<HTMLInputElement | null>(null);
const camera = ref<HTMLInputElement | null>(null);
const queue: { item: Item; file: File }[] = [];
let running = 0;
let inflight: Promise<void> | null = null;
let savedKeys = items.value.map((item) => item.key);
let saving: Promise<void> | null = null;
let again = false;
let lastMoved: Item | null = null;
const waiting = new Map<string, Item>();
const deletes = new Set<Promise<void>>();
// IMGDEL1: every delete saves the case, so they go out one at a time, in the order they were removed (the undo window belongs to the last one only).
let deleteChain: Promise<void> = Promise.resolve();
// What a delete answered when it failed: kept (the tile came back) until the next upload, move or folder, never wiped by the next remove.
const deleteFailures = ref<{ name: string; reasonKey: string }[]>([]);
// Confirmed deleted here: a read of the case that was taken earlier and arrives later still lists them.
const removedIds = new Set<string>();
let undoable: { item: Item; index: number; timer: ReturnType<typeof setTimeout> } | { folder: FolderTile; index: number; timer: ReturnType<typeof setTimeout> } | null = null;

const done = computed(() => items.value.filter((item): item is Item & { image: CaseImage } => item.image !== null));
const coverKey = computed(() => done.value.find((item) => item.image.kind === 'Image')?.key ?? null);

// After the server confirmed a change (its version changed with it), never before. A file whose delete is still waiting is on the server, so it is still listed.
const notify = () => emit('changed', [...done.value.map((item) => item.image), ...[...waiting.values()].flatMap((item) => (item.image ? [item.image] : []))]);

// UPLOAD2: the case's files changed from elsewhere (an upload link, another session; the page read the case again). A file that is new in the list joins the end; a file that came from the server (its key is its id) and was
// in the earlier list but is not in this one is dropped. What this uploader sent itself keeps its "pending-..." key and is recognised by its image id, so it never shows twice when the list comes back as props; it is never
// dropped here either (a read that was taken before the upload finished, and arrives late, does not know it), nor is a file that waits for its delete.
watch(() => props.images, (now, before) => {
  const known = new Set(items.value.flatMap((item) => (item.image ? [item.key, item.image.id] : [item.key])));
  for (const image of now) {
    if (known.has(image.id) || waiting.has(image.id) || removedIds.has(image.id)) continue;
    items.value.push({ key: image.id, name: image.originalFileName, image, progress: 1, errorKey: null, preview: null });
    savedKeys.push(image.id);
  }

  const present = new Set(now.map((image) => image.id));
  const gone = before.filter((image) => !present.has(image.id) && !waiting.has(image.id)).map((image) => image.id);
  if (gone.length > 0) {
    items.value = items.value.filter((item) => item.image === null || item.key !== item.image.id || !gone.includes(item.image.id));
    savedKeys = savedKeys.filter((key) => !gone.includes(key));
  }
});

const label = (item: Item, index: number) => t('shell.upload.imageLabel', { n: index + 1, name: item.name });
const isMovable = (item: Item) => item.image !== null;

function add(files: FileList | null) {
  failureKey.value = '';
  deleteFailures.value = [];
  const added = Array.from(files ?? []);
  for (const file of added) {
    const item: Item = { key: `pending-${crypto.randomUUID()}`, name: file.name, image: null, progress: 0, errorKey: null, preview: URL.createObjectURL(file) };
    items.value.push(item);
    queue.push({ item: items.value.at(-1) as Item, file });
  }

  if (photos.value) photos.value.value = '';
  if (camera.value) camera.value.value = '';
  if (added.length > 0) line.value = { text: t('shell.upload.started', { count: added.length }) };
  pump();
}

// One upload at a time: each one changes the case's version, so two at once would conflict.
function pump() {
  while (running < 1 && queue.length > 0) {
    const next = queue.shift() as { item: Item; file: File };
    running++;
    const sending = send(next.item, next.file).finally(() => {
      running--;
      inflight = null;
      pump();
    });
    inflight = sending;
  }
}

async function send(item: Item, file: File) {
  const progress = (fraction: number) => {
    item.progress = fraction;
  };
  let result = await uploadCaseImage(props.caseId, file, progress, props.folderId ?? null);
  for (let retry = 0; retry < 2 && !result.ok && result.code === 'Conflict.Concurrency'; retry++) {
    result = await uploadCaseImage(props.caseId, file, progress, props.folderId ?? null);
  }
  if (!result.ok) {
    item.errorKey = errorMessageKey(result);
    line.value = { text: t('shell.upload.failed', { name: item.name, reason: t(item.errorKey) }) };
    return;
  }

  item.image = result.data;
  item.progress = 1;
  if (item.preview) URL.revokeObjectURL(item.preview);
  item.preview = null;
  const at = items.value.indexOf(item);
  const lastDone = items.value.reduce((last, other, index) => (other.image !== null && other !== item ? index : last), -1);
  items.value = moveItem(items.value, at, at > lastDone ? lastDone + 1 : at);
  if (!savedKeys.includes(item.key)) savedKeys.push(item.key);
  line.value = { text: t('shell.upload.uploaded', { name: item.name }), ok: true };
  notify();
}

function discard(item: Item) {
  if (item.preview) URL.revokeObjectURL(item.preview);
  items.value = items.value.filter((other) => other !== item);
}

function remove(item: Item) {
  if (!item.image) {
    discard(item);
    return;
  }

  void settleDelete();
  const index = items.value.indexOf(item);
  items.value = items.value.filter((other) => other !== item);
  waiting.set(item.image.id, item);
  undoable = { item, index, timer: setTimeout(() => void settleDelete(), undoMilliseconds) };
  undoName.value = item.name;
}

function undoDelete() {
  const pending = undoable;
  if (!pending) return;
  clearTimeout(pending.timer);
  undoable = null;
  undoName.value = null;
  if ('folder' in pending) {
    folderTiles.value.splice(Math.min(pending.index, folderTiles.value.length), 0, pending.folder);
    line.value = { text: t('shell.upload.restored') };
    return;
  }

  if (!pending.item.image) return;
  waiting.delete(pending.item.image.id);
  items.value.splice(Math.min(pending.index, items.value.length), 0, pending.item);
  line.value = { text: t('shell.upload.restored') };
  resaveIfServerDiffers(pending.item);
}

// An order saved while the delete waited put the file last on the server; the screen has it back in its place.
function resaveIfServerDiffers(item: Item) {
  if (!savedKeys.includes(item.key)) requestSave();
}

// A delete and an order save both save the case: when they collide the server answers a concurrency conflict (as for an upload).
async function deleteWithRetry(id: string) {
  let result = await removeCaseImage(props.caseId, id);
  for (let retry = 0; retry < 3 && !result.ok && result.code === 'Conflict.Concurrency'; retry++) {
    result = await removeCaseImage(props.caseId, id);
  }
  return result;
}

// Puts a delete at the end of the queue: it starts when the ones before it have answered.
function queueDelete(job: () => Promise<void>): Promise<void> {
  const request: Promise<void> = (deletes.size === 0 ? job() : deleteChain.then(job)).finally(() => deletes.delete(request));
  deleteChain = request.catch(() => undefined);
  deletes.add(request);
  return request;
}

function failDelete(name: string, result: Parameters<typeof errorMessageKey>[0]) {
  deleteFailures.value = [...deleteFailures.value, { name, reasonKey: errorMessageKey(result) }];
}

// Sends the delete that is waiting out its undo window (now, instead of at the end of the window).
function settleDelete(): Promise<void> {
  const pending = undoable;
  if (!pending) return Promise.resolve();
  clearTimeout(pending.timer);
  undoable = null;
  undoName.value = null;
  if ('folder' in pending) return settleFolderDelete(pending.folder, pending.index);
  if (!pending.item.image) return Promise.resolve();
  const { item } = pending;
  const id = pending.item.image.id;
  return queueDelete(async () => {
    const result = await deleteWithRetry(id);
    waiting.delete(id);
    if (!result.ok && result.status !== 404) {
      items.value.splice(Math.min(pending.index, items.value.length), 0, item);
      failDelete(item.name, result);
      resaveIfServerDiffers(item);
      return;
    }

    removedIds.add(id);
    savedKeys = savedKeys.filter((key) => key !== item.key);
    line.value = { text: t('shell.upload.removed', { name: item.name }), ok: true };
    notify();
  });
}

// Folders: only an empty one can go (a folder with files answers 409 and the tile comes back with the reason).
function removeFolder(tile: FolderTile) {
  if (!tile.id) {
    folderTiles.value = folderTiles.value.filter((other) => other !== tile);
    return;
  }

  void settleDelete();
  const index = folderTiles.value.indexOf(tile);
  folderTiles.value = folderTiles.value.filter((other) => other !== tile);
  undoable = { folder: tile, index, timer: setTimeout(() => void settleDelete(), undoMilliseconds) };
  undoName.value = tile.name;
}

function settleFolderDelete(tile: FolderTile, index: number): Promise<void> {
  const id = tile.id as string;
  return queueDelete(async () => {
    let result = await removeCaseFolder(props.caseId, id);
    for (let retry = 0; retry < 3 && !result.ok && result.code === 'Conflict.Concurrency'; retry++) {
      result = await removeCaseFolder(props.caseId, id);
    }

    if (!result.ok && result.status !== 404) {
      folderTiles.value.splice(Math.min(index, folderTiles.value.length), 0, tile);
      failDelete(tile.name, result);
      return;
    }

    line.value = { text: t('shell.upload.removed', { name: tile.name }), ok: true };
  });
}

async function addFolder() {
  failureKey.value = '';
  deleteFailures.value = [];
  if (folderTiles.value.some((tile) => tile.editing)) return;
  folderTiles.value.push({ key: `new-${crypto.randomUUID()}`, id: null, name: '', count: 0, editing: true });
  await nextTick();
  document.querySelector<HTMLInputElement>('[data-testid="folder-name"]')?.focus();
}

function cancelFolder(tile: FolderTile) {
  tile.editing = false;
  folderTiles.value = folderTiles.value.filter((other) => other !== tile);
}

// Enter or leaving the field keeps a name; an empty name is no folder.
async function keepFolder(tile: FolderTile, typed: string) {
  if (!tile.editing) return;
  const name = typed.trim();
  if (!name) {
    cancelFolder(tile);
    return;
  }

  tile.editing = false;
  tile.name = name;
  const request: Promise<void> = createFolder(tile, name).finally(() => deletes.delete(request));
  deletes.add(request);
  return request;
}

async function createFolder(tile: FolderTile, name: string) {
  let result = await createCaseFolder(props.caseId, name);
  for (let retry = 0; retry < 3 && !result.ok && result.code === 'Conflict.Concurrency'; retry++) {
    result = await createCaseFolder(props.caseId, name);
  }

  if (!result.ok) {
    cancelFolder(tile);
    failureKey.value = errorMessageKey(result);
    return;
  }

  tile.id = result.data.id;
  tile.name = result.data.title;
  line.value = { text: t('shell.upload.folderAdded', { name: tile.name }), ok: true };
}

function onMove(from: number, to: number) {
  const moved = items.value[from] as Item;
  items.value = moveItem(items.value, from, to);
  lastMoved = moved;
  failureKey.value = '';
  deleteFailures.value = [];
  requestSave();
}

function requestSave() {
  again = true;
  saving ??= saveOrder().finally(() => {
    saving = null;
  });
}

async function saveOrder() {
  let stored = false;
  let retries = 0;
  while (again) {
    again = false;
    const shown = done.value.map((item) => item.key);
    const ids = orderIds(done.value.map((item) => item.image.id), [...waiting.keys()]);
    const result = await reorderCaseImages(props.caseId, ids, props.folderId ?? null);
    if (result.ok) {
      savedKeys = shown;
      stored = true;
      continue;
    }

    // An upload that landed (or is committing) meanwhile: the set changed, or both saved the case at once.
    const raced = result.code === 'Case.ImagesChanged' || result.code === 'Conflict.Concurrency';
    const setChangedMeanwhile = result.code === 'Case.ImagesChanged' && orderIds(done.value.map((item) => item.image.id), [...waiting.keys()]).length !== ids.length;
    if (raced && (inflight || setChangedMeanwhile || (result.code === 'Conflict.Concurrency' && retries++ < 3))) {
      await inflight?.catch(() => undefined);
      again = true;
      continue;
    }

    items.value = applyOrder(items.value, savedKeys);
    failureKey.value = errorMessageKey(result);
    if (result.code === 'Case.ImagesChanged') emit('stale');
    return;
  }

  if (!stored) return;
  notify();
  const moved = lastMoved;
  const detail = moved === null ? '' : ` · ${moved.key === coverKey.value ? t('shell.upload.nowCover', { name: moved.name }) : t('shell.upload.movedTo', { name: moved.name, n: items.value.indexOf(moved) + 1 })}`;
  line.value = { text: `${t('shell.upload.orderSaved')}${detail}`, ok: true };
}

// Done waits for what is still going out: the page reloads the case right after, and an upload cut off here would be missing there.
async function finish() {
  finishing.value = true;
  while (inflight) await inflight.catch(() => undefined);
  await settleDelete();
  await Promise.allSettled([...deletes]);
  await saving;
  finishing.value = false;
  emit('done');
}

function onDropFiles(event: DragEvent) {
  if (event.dataTransfer?.files.length) add(event.dataTransfer.files);
}

// Closing the tab inside the undo window: the delete still goes out.
function onPageHide() {
  const pending = undoable;
  if (pending && 'item' in pending && pending.item.image) removeCaseImageOnLeave(props.caseId, pending.item.image.id);
}

onMounted(() => window.addEventListener('pagehide', onPageHide));

onBeforeUnmount(() => {
  window.removeEventListener('pagehide', onPageHide);
  void settleDelete();
  for (const item of items.value) {
    if (item.preview) URL.revokeObjectURL(item.preview);
  }
});
</script>

<template>
  <div class="uploader" data-testid="uploader" @dragover.prevent @drop.prevent="onDropFiles">
    <div v-if="titleLine" class="ghead">
      <h2 :id="headingId" class="gtitle" tabindex="-1">{{ t('shell.gallery.heading') }}</h2>
      <span class="cnt">{{ items.length + folderTiles.length }}</span>
      <span class="grow" />
      <button type="button" class="gbtn" data-testid="upload-button" @click="photos?.click()">
        <Icon class="ic" name="upload_file" size="18" />{{ t('shell.upload.upload') }}
      </button>
      <button v-if="!folderId" type="button" class="gbtn" data-testid="folder-button" @click="addFolder">
        <Icon class="ic" name="create_new_folder" size="18" />{{ t('shell.upload.folder') }}
      </button>
      <button type="button" class="gbtn pri" :disabled="finishing" @click="finish">{{ t('shell.caseActions.done') }}</button>
    </div>
    <div v-else class="drop">
      <span class="dt">{{ t('shell.upload.drop') }}</span>
      <div class="tiles">
        <button type="button" class="tile cam-tile" @click="camera?.click()">
          <Icon class="ic" name="photo_camera" />{{ t('shell.upload.camera') }}
        </button>
        <button type="button" class="tile" @click="photos?.click()">
          <Icon class="ic" name="add_photo_alternate" />
          <span class="dk">{{ t('shell.upload.chooseFiles') }}</span><span class="ph">{{ t('shell.upload.photos') }}</span>
        </button>
      </div>
    </div>
    <input ref="camera" class="sr-only" type="file" accept="image/*" capture="environment" tabindex="-1" aria-hidden="true"
           data-testid="camera-input" @change="add(($event.target as HTMLInputElement).files)"
    >
    <input ref="photos" class="sr-only" type="file" multiple tabindex="-1" aria-hidden="true"
           data-testid="photos-input" @change="add(($event.target as HTMLInputElement).files)"
    >
    <div v-if="failureKey" class="note bad" role="alert">{{ t(failureKey) }}</div>
    <div v-if="deleteFailures.length > 0" class="note bad" role="alert" data-testid="delete-failures"><div v-for="(failure, index) in deleteFailures" :key="index">{{ t('shell.upload.notRemoved', { name: failure.name }) }} {{ t(failure.reasonKey) }}</div></div>
    <SortableTiles v-if="items.length > 0 || folderTiles.length > 0" :items="items" :movable="isMovable" :label="label" :list-label="t('shell.upload.listLabel')" test-id="upload-item" @move="onMove">
      <template #default="{ item }">
        <div class="sin" :class="{ file: !item.preview && !item.image?.thumbnails, failed: item.errorKey }">
          <img v-if="item.image?.thumbnails" :src="item.image.thumbnails.small" alt="" draggable="false">
          <FileIcon v-else-if="item.image" class="tileicon" />
          <img v-else-if="item.preview" :src="item.preview" alt="" draggable="false">
          <progress v-if="!item.image && !item.errorKey" class="pb" max="1" :value="item.progress" :aria-label="t('shell.upload.progress', { name: item.name })" />
          <span v-if="!item.image && !item.errorKey" class="pct">{{ t('shell.upload.uploading', { percent: Math.round(item.progress * 100) }) }}</span>
        </div>
        <span v-if="item.key === coverKey" class="cover">{{ t('shell.upload.cover') }}</span>
        <button v-if="item.image || item.errorKey" type="button" class="rm" :aria-label="t('shell.upload.remove', { name: item.name })"
                :title="t('shell.upload.remove', { name: item.name })" @click="remove(item)"
        >
          <Icon name="close" size="18" />
        </button>
        <span class="cap">{{ item.name }}<small v-if="item.errorKey" class="err">{{ t(item.errorKey) }}</small></span>
      </template>
      <template #after>
        <li v-for="tile in folderTiles" :key="tile.key" class="stile folder" :aria-label="t('shell.upload.folderLabel', { name: tile.name })" data-testid="folder-tile">
          <div class="sin folderin">
            <svg viewBox="0 0 52 42" aria-hidden="true"><path d="M2 6a4 4 0 0 1 4-4h14l5 6h21a4 4 0 0 1 4 4v24a4 4 0 0 1-4 4H6a4 4 0 0 1-4-4z" fill="currentColor" /></svg>
          </div>
          <button v-if="tile.id && tile.count === 0 && !tile.editing" type="button" class="rm" :aria-label="t('shell.upload.remove', { name: tile.name })"
                  :title="t('shell.upload.remove', { name: tile.name })" @click="removeFolder(tile)"
          >
            <Icon name="close" size="18" />
          </button>
          <input v-if="tile.editing" class="fname" type="text" maxlength="200" :aria-label="t('shell.upload.folderName')"
                 :placeholder="t('shell.upload.folderName')" data-testid="folder-name"
                 @keydown.enter.prevent="keepFolder(tile, ($event.target as HTMLInputElement).value)"
                 @keydown.esc.prevent.stop="cancelFolder(tile)"
                 @blur="keepFolder(tile, ($event.target as HTMLInputElement).value)"
          >
          <span v-else class="cap">{{ tile.name }}</span>
        </li>
      </template>
    </SortableTiles>
    <p v-if="folderTiles.length > 0" class="hint" data-testid="folder-hint">{{ t('shell.upload.folderHint') }}</p>
    <p v-if="items.length > 0" class="hint">{{ t('shell.upload.orderHint') }}</p>
    <div class="live" role="status" aria-live="polite" data-testid="upload-line">
      <span v-if="line.ok" class="saved"><Icon name="check" size="16" /> {{ line.text }}</span>
      <template v-else>{{ line.text }}</template>
      <span v-if="undoName !== null" class="undoline" data-testid="undo-line">{{ line.text ? ' · ' : '' }}{{ t('shell.upload.deleted', { name: undoName }) }}<button type="button" class="undo" data-testid="undo-delete" @click="undoDelete">{{ t('shell.upload.undo') }}</button></span>
    </div>
  </div>
</template>
