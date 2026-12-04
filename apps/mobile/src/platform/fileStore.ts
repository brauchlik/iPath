import { Directory, Filesystem } from '@capacitor/filesystem';
import type { FileStore } from './types';

// Files in the app's private folder (Directory.Data: not shared, not backed up per data_extraction_rules.xml). What is written here is already
// encrypted by the image vault; this layer only keeps bytes by name.
const folder = 'media';

function toBase64(bytes: Uint8Array): string {
  let text = '';
  for (let i = 0; i < bytes.length; i += 0x8000) text += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
  return btoa(text);
}

function fromBase64(data: string): Uint8Array {
  const text = atob(data);
  const bytes = new Uint8Array(text.length);
  for (let i = 0; i < text.length; i++) bytes[i] = text.charCodeAt(i);
  return bytes;
}

const path = (name: string) => `${folder}/${name}`;

export const capacitorFileStore: FileStore = {
  async write(name, bytes) {
    await Filesystem.writeFile({ path: path(name), data: toBase64(bytes), directory: Directory.Data, recursive: true });
  },
  async read(name) {
    try {
      const { data } = await Filesystem.readFile({ path: path(name), directory: Directory.Data });
      return typeof data === 'string' ? fromBase64(data) : new Uint8Array(await data.arrayBuffer());
    } catch {
      return null;
    }
  },
  async remove(name) {
    await Filesystem.deleteFile({ path: path(name), directory: Directory.Data }).catch(() => undefined);
  },
  async list() {
    try {
      const { files } = await Filesystem.readdir({ path: folder, directory: Directory.Data });
      return files.map((f) => f.name);
    } catch {
      return [];
    }
  },
  async removeAll() {
    await Filesystem.rmdir({ path: folder, directory: Directory.Data, recursive: true }).catch(() => undefined);
  },
};
