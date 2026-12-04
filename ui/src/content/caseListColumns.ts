// Which columns of the case list row (mockup 24) a list has. A column that is empty for the WHOLE filtered list (the server's flags
// hasAccessionNo, hasBodySite, hasCaseType, not the page) is left out on every page, so columns never jump while paging; in a mixed
// list a column stays and the old rows leave its cells empty (no dashes, a missing line is not drawn).
export interface ListFlags {
  hasAccessionNo?: boolean;
  hasBodySite?: boolean;
  hasCaseType?: boolean;
}

export interface RowColumns {
  accession: boolean;
  bodySite: boolean;
  type: boolean;
  // The desktop column "Accession / Body site"; without it the list has three columns.
  detail: boolean;
}

export function rowColumns(flags: ListFlags | null | undefined): RowColumns {
  const accession = flags?.hasAccessionNo === true;
  const bodySite = flags?.hasBodySite === true;
  return { accession, bodySite, type: flags?.hasCaseType === true, detail: accession || bodySite };
}
