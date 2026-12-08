// @vitest-environment jsdom
import { describe, expect, it } from 'vitest';
import { activeChipCount, activeFilters, emptyListState } from '../../src/content/caseList';
import { rowAction, type RowEvent } from '../../src/content/rowClick';
import { switchOptions } from '../../src/content/settingSwitch';

const row = document.createElement('tr');
row.innerHTML = '<td><a href="/x">name</a></td><td><span id="plain">text</span></td><td><button id="bell"><svg id="icon"></svg></button></td><td><input id="box" type="checkbox"></td>';
const event = (target: string, patch: Partial<RowEvent> = {}): RowEvent => ({
  type: 'click', button: 0, target: row.querySelector(target), defaultPrevented: false, ctrlKey: false, metaKey: false, shiftKey: false, altKey: false, ...patch,
});

describe('rowAction (whole-row click)', () => {
  it('opens on a plain click in the row', () => {
    expect(rowAction(event('#plain'), row)).toBe('open');
  });

  it('leaves clicks on links, buttons (and what is inside them) and inputs to themselves', () => {
    for (const target of ['a', '#bell', '#icon', '#box']) expect(rowAction(event(target), row)).toBeNull();
  });

  it('opens a new tab for ctrl, meta and shift clicks and for a middle click, nothing for alt or a right click', () => {
    expect(rowAction(event('#plain', { ctrlKey: true }), row)).toBe('tab');
    expect(rowAction(event('#plain', { metaKey: true }), row)).toBe('tab');
    expect(rowAction(event('#plain', { shiftKey: true }), row)).toBe('tab');
    expect(rowAction(event('#plain', { type: 'auxclick', button: 1 }), row)).toBe('tab');
    expect(rowAction(event('#plain', { type: 'auxclick', button: 2 }), row)).toBeNull();
    expect(rowAction(event('#plain', { altKey: true }), row)).toBeNull();
    expect(rowAction(event('#plain', { button: 2 }), row)).toBeNull();
  });

  it('does nothing for a handled click or while text is selected', () => {
    expect(rowAction(event('#plain', { defaultPrevented: true }), row)).toBeNull();
    expect(rowAction(event('#plain'), row, 'some text')).toBeNull();
  });
});

describe('activeFilters (the phone filter badge and chips)', () => {
  const offered = ['mine', 'unread', 'drafts'] as const;
  it('is empty for the empty state', () => {
    expect(activeFilters(emptyListState, offered)).toEqual([]);
  });

  it('lists the search (when long enough) and each chip that is on; the badge counts the chips only', () => {
    const active = activeFilters({ ...emptyListState, search: ' ab ', unread: true, mine: true }, offered);
    expect(active).toEqual(['search', 'mine', 'unread']);
    expect(activeChipCount(active)).toBe(2);
    expect(activeFilters({ ...emptyListState, search: 'a' }, offered)).toEqual([]);
  });

  it('ignores a chip the list does not offer', () => {
    expect(activeFilters({ ...emptyListState, mine: true, unread: true }, ['unread'])).toEqual(['unread']);
  });
});

describe('switchOptions (on/off is a switch)', () => {
  const on = { value: 'on', label: 'On' };
  const off = { value: 'off', label: 'Off' };
  const inherit = { value: 'inherit', label: 'As community' };
  it('is a switch for exactly on and off with an on or off value', () => {
    expect(switchOptions([off, on], 'on')).toEqual({ on, off });
  });

  it('is no switch for three options, one option, other values or no options', () => {
    expect(switchOptions([inherit, on, off], 'on')).toBeNull();
    expect(switchOptions([off], 'off')).toBeNull();
    expect(switchOptions([inherit, off], 'off')).toBeNull();
    expect(switchOptions([on, off], 'inherit')).toBeNull();
    expect(switchOptions(undefined, 'on')).toBeNull();
  });
});
