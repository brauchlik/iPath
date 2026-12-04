import type { IconName } from '../components/Icon.vue';

// One declaration for every action a toolbar can show (concept 26, "actions"): core actions and later modules declare
// the same shape. required() reads only what the API says the caller may do (CaseDetails.can, GroupSummary.access);
// an action the caller may not use is not rendered, never greyed. The handler is what clicking does.
export type ActionGroup = 'nav' | 'write' | 'view' | 'share' | 'manage' | 'module';

// The order of the groups in the toolbar; a thin separator stands between two groups.
const groupOrder: readonly ActionGroup[] = ['nav', 'write', 'view', 'share', 'manage', 'module'];

export interface ActionDeclaration<TContext> {
  id: string;
  icon: IconName;
  // i18n keys: the short word under the icon, and the full name (tooltip, accessible name).
  teaserKey: string;
  labelKey: string;
  group: ActionGroup;
  primary?: boolean;
  // Only moderators and admins use it: drawn with the amber tint (principle 10).
  admin?: boolean;
  // A toggle: whether it is switched on now.
  pressed?: (context: TContext) => boolean;
  // Values for the i18n keys, for a name that depends on where you are (the back button names its destination).
  params?: (context: TContext) => Record<string, string>;
  required: (context: TContext) => boolean;
  run: (context: TContext) => void;
}

// What a toolbar renders: a declaration bound to its context.
export interface ToolbarAction {
  id: string;
  icon: IconName;
  teaserKey: string;
  labelKey: string;
  group: ActionGroup;
  primary: boolean;
  admin: boolean;
  pressed: boolean;
  params: Record<string, string>;
  run: () => void;
}

// The allowed actions, grouped in the toolbar's order (nav · write · view · share · manage · module), declaration order within a
// group. The order is the priority: what does not fit on the toolbar's first line sits behind its ⌄ +n toggle.
export function resolveActions<TContext>(declarations: readonly ActionDeclaration<TContext>[], context: TContext): ToolbarAction[] {
  return groupOrder.flatMap((group) =>
    declarations
      .filter((declaration) => declaration.group === group && declaration.required(context))
      .map((declaration) => ({
        id: declaration.id,
        icon: declaration.icon,
        teaserKey: declaration.teaserKey,
        labelKey: declaration.labelKey,
        group: declaration.group,
        primary: declaration.primary ?? false,
        admin: declaration.admin ?? false,
        pressed: declaration.pressed?.(context) ?? false,
        params: declaration.params?.(context) ?? {},
        run: () => declaration.run(context),
      })),
  );
}
