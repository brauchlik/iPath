import type { BodySiteQualifier, BodySiteQualifierAxis, BodySiteQualifierOption } from '../api/types';

// BSQ1: keep only qualifiers whose axis still applies; a stored code no longer in the ValueSet stays (shown raw) unless its axis is gone.
export function pruneQualifiers(qualifiers: readonly BodySiteQualifier[], axes: readonly BodySiteQualifierAxis[]): BodySiteQualifier[] {
  const byAxis = new Map(qualifiers.map((q) => [q.axis, q]));
  return axes.flatMap((axis) => {
    const q = byAxis.get(axis.axis);
    return q ? [q] : [];
  });
}

export function qualifierOption(axis: BodySiteQualifierAxis, qualifier: BodySiteQualifier | undefined): BodySiteQualifierOption | undefined {
  return qualifier ? axis.options.find((o) => o.code === qualifier.code && o.system === qualifier.system) : undefined;
}

// The raw code is shown when the stored option is no longer in the ValueSet (Data Import MSQ1 rule).
export function qualifierDisplay(axis: BodySiteQualifierAxis | undefined, qualifier: BodySiteQualifier): string {
  return (axis ? qualifierOption(axis, qualifier)?.display : undefined) ?? qualifier.title ?? qualifier.code;
}

export function qualifierText(axes: readonly BodySiteQualifierAxis[], qualifiers: readonly BodySiteQualifier[]): string {
  return qualifiers.map((q) => qualifierDisplay(axes.find((a) => a.axis === q.axis), q)).join(' · ');
}
