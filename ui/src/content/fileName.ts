const imageExtension = /\.(jpe?g|png|tiff?|svs|gif|webp|bmp)$/i;

// The strip's name of a file without a stain: the case's own accession number at the start and the image extension
// left out ("B26-04711_A3_p120_20x.jpg" -> "A3_p120_20x"); the full name when nothing would be left.
export function shortFileName(name: string, accessionNo: string | null): string {
  const prefix = accessionNo?.trim() ?? '';
  const rest = prefix !== '' && name.toLowerCase().startsWith(prefix.toLowerCase()) ? name.slice(prefix.length) : name;
  return rest.replace(imageExtension, '').replace(/^[_\- .]+/, '') || name;
}

export const stripName = (file: { stain: string | null; title: string }, accessionNo: string | null): string =>
  file.stain || shortFileName(file.title, accessionNo);

// A name for one line (MOB7): the stem may shrink to an ellipsis, the extension stays whole ("B26-04711_A3_p120_20x_very_lo….jpg"). The extension is the last
// dot and up to 8 letters or digits after it; a name with none, or only a leading dot, is all stem.
export function splitName(name: string): { stem: string; ext: string } {
  const at = name.lastIndexOf('.');
  const ext = at > 0 ? name.slice(at) : '';
  return /^\.[A-Za-z0-9]{1,8}$/.test(ext) ? { stem: name.slice(0, at), ext } : { stem: name, ext: '' };
}
