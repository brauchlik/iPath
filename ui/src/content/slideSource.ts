import type { CaseImage } from '../api/types';
import { serverPath } from '../api/transport';
import { browserCanShow } from './gallery';

// What the file view does with a stored file (V1a): an image and a slide open in the viewer, every other file shows its
// icon, name and a download button.
export type ViewerKind = 'image' | 'dzi' | 'tiff' | 'unavailable' | 'download';

export function viewerKind(file: CaseImage): ViewerKind {
  if (!file.available) return 'unavailable';
  if (file.kind === 'File') return 'download';
  const kind = file.kind === 'Image' ? 'image' : file.contentType === 'image/tiff' ? 'tiff' : 'dzi';
  // An address the app may not ask for (a foreign host in the server's answer, MOB7, see serverPath) is a picture it cannot show: nothing is requested.
  return viewerAddress(file, kind) === null ? 'unavailable' : kind;
}

// Only files the viewer can show are offered in the focus view.
export const hasViewer = (file: CaseImage): boolean => {
  const kind = viewerKind(file);
  return kind === 'image' || kind === 'dzi' || kind === 'tiff';
};

export type SlideSource =
  | { kind: 'image'; url: string }
  | { kind: 'dzi'; url: string }
  | { kind: 'tiff'; url: string };

// The path the viewer asks for: an image from its original when the browser can show that type, else from its largest thumbnail; a slide from its download
// address. Null when the app must not ask for it (serverPath).
function viewerAddress(file: CaseImage, kind: 'image' | 'dzi' | 'tiff'): string | null {
  return serverPath(kind === 'image' ? (browserCanShow(file.contentType) || !file.thumbnails ? file.original : file.thumbnails.large) : file.download);
}

// An image is shown from its original when the browser can show that type, else from its largest thumbnail; a .dzi.zip
// through its descriptor; a pyramid TIFF / SVS as it is stored, read by range requests.
export function slideSource(file: CaseImage): SlideSource | null {
  const kind = viewerKind(file);
  if (kind !== 'image' && kind !== 'dzi' && kind !== 'tiff') return null;
  const path = viewerAddress(file, kind);
  if (path === null) return null;
  return kind === 'dzi' ? { kind, url: `${path}/dzi` } : { kind, url: path };
}
