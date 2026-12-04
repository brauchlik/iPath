import type { CaseImage, DocumentNode, FileKind } from '../../src/api/types';

// Document nodes as the API sends them, for the tests of the gallery and the file view.
export function storedImage(id: string, kind: FileKind = 'Image', contentType = 'image/jpeg', name = `${id}.jpg`): CaseImage {
  return {
    id, position: 0, originalFileName: name, contentType, size: 1000, original: `https://ipath.test/api/${kind === 'Image' ? 'images' : 'files'}/${id}`,
    thumbnails: kind === 'File' ? null : { small: `/s/${id}`, medium: `/m/${id}`, large: `/l/${id}` }, available: true, kind,
    download: `https://ipath.test/api/files/${id}`,
  };
}

const bare = { title: null, description: null, stain: null, magnification: null, children: [] as DocumentNode[], externalSlide: null, image: null, file: null };

export const imageNode = (id: string, title: string | null = null): DocumentNode =>
  ({ ...bare, id, kind: 'Image', title, image: storedImage(id) });

export const wsiNode = (id: string, contentType = 'application/zip', title: string | null = null): DocumentNode =>
  ({ ...bare, id, kind: 'Wsi', title, file: storedImage(id, 'Wsi', contentType, `${id}.dzi.zip`) });

export const fileNode = (id: string, title: string | null = null): DocumentNode =>
  ({ ...bare, id, kind: 'File', title, file: storedImage(id, 'File', 'application/octet-stream', `${id}.txt`) });

export const folderNode = (id: string, children: DocumentNode[], description: string | null = null): DocumentNode =>
  ({ ...bare, id, kind: 'Folder', title: id, description, children });

export const externalSlideNode = (id: string): DocumentNode =>
  ({ ...bare, id, kind: 'ExternalSlide', externalSlide: { url: 'https://x.test', host: 'x.test' } });
