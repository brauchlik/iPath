import { describe, expect, it } from 'vitest';
import { canPreviewPdf, isPdf, pdfPreviewPath } from '../../src/content/pdfPreview';

describe('REVIEW3 R19: PDF preview in the file viewer', () => {
  it('previews only in a desktop browser that shows PDFs itself, never in the app or on a phone', () => {
    expect(canPreviewPdf({ app: false, pdfViewerEnabled: true, narrow: false })).toBe(true);
    expect(canPreviewPdf({ app: true, pdfViewerEnabled: true, narrow: false })).toBe(false);
    expect(canPreviewPdf({ app: false, pdfViewerEnabled: true, narrow: true })).toBe(false);
    expect(canPreviewPdf({ app: false, pdfViewerEnabled: false, narrow: false })).toBe(false);
    expect(canPreviewPdf({ app: false, pdfViewerEnabled: undefined, narrow: false })).toBe(false);
  });

  it('knows a PDF by its stored type only', () => {
    expect(isPdf('application/pdf')).toBe(true);
    expect(isPdf('Application/PDF; charset=binary')).toBe(true);
    expect(isPdf('application/octet-stream')).toBe(false);
  });

  it('builds the preview address from the path of the download address, never from its host', () => {
    expect(pdfPreviewPath('https://files.example.org/api/files/7b1c')).toBe('/api/files/7b1c/preview');
    expect(pdfPreviewPath('/api/files/7b1c')).toBe('/api/files/7b1c/preview');
  });
});
