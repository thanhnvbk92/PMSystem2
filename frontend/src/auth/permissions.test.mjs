// node --test src/auth  (npm test)
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { MODULES } from '../modules.js';
import { canView, canEdit, hasSpecial, visibleModules, firstAllowedTab } from './permissions.js';

const me = (permissions, isAdmin = false) => ({ username: 'u', isAdmin, permissions });
const ids = (mods) => mods.flatMap(m => m.groups.flatMap(g => g.items.map(i => i.id)));

test('admin_sees_all', () => {
  const admin = me({}, true);
  assert.equal(canView(admin, 'cpk'), true);
  assert.equal(canEdit(admin, 'master/lines'), true);
  assert.equal(hasSpecial(admin, 'machine.control'), true);
  assert.deepEqual(ids(visibleModules(MODULES, admin)), ids(MODULES));
});

test('view_only_cannot_edit', () => {
  const u = me({ cpk: 'view', analytics: 'edit' });
  assert.equal(canView(u, 'cpk'), true);
  assert.equal(canEdit(u, 'cpk'), false);
  assert.equal(canView(u, 'analytics'), true, 'edit implies view');
  assert.equal(canEdit(u, 'analytics'), true);
});

test('module_hidden_when_no_pages', () => {
  const mods = visibleModules(MODULES, me({ cpk: 'view' }));
  assert.equal(mods.length, 1);
  assert.equal(mods[0].id, 'fct');
  assert.deepEqual(ids(mods), ['cpk']);
  assert.ok(mods[0].groups.every(g => g.items.length > 0), 'empty groups removed');
});

test('special_requires_grant', () => {
  assert.equal(hasSpecial(me({ cpk: 'edit' }), 'machine.control'), false);
  assert.equal(hasSpecial(me({ 'machine.control': 'edit' }), 'machine.control'), true);
  assert.equal(hasSpecial(me({ 'machine.control': 'view' }), 'machine.control'), false, 'special needs edit level');
});

test('first_allowed_tab', () => {
  assert.equal(firstAllowedTab(MODULES, me({ cpk: 'view', 'pc-list': 'view' })), 'cpk');
  assert.equal(firstAllowedTab(MODULES, me({})), null);
});

test('unknown_page_denied', () => {
  assert.equal(canView(me({ cpk: 'view' }), 'nope'), false);
  assert.equal(canView(null, 'cpk'), false);
  assert.equal(canEdit(undefined, 'cpk'), false);
});

test('admin_module_requires_accounts_manage', () => {
  const adminIds = ['admin/users', 'admin/groups', 'admin/audit'];
  const without = ids(visibleModules(MODULES, me({ cpk: 'edit', 'accounts.manage': 'view' })));
  assert.ok(adminIds.every(id => !without.includes(id)), 'no accounts.manage edit -> no admin pages');
  const withIt = visibleModules(MODULES, me({ 'accounts.manage': 'edit' }));
  assert.deepEqual(withIt.map(m => m.id), ['admin']);
  assert.deepEqual(ids(withIt), adminIds);
});

test('pmai_module_hidden_for_screen_accounts', () => {
  const ids = (me) => visibleModules(MODULES, me).map(m => m.id);
  const screen = { kind: 'screen', isAdmin: false, permissions: { 'pmai/chat': 'view', dashboard: 'view' } };
  assert.ok(!ids(screen).includes('pmai'));
  assert.ok(ids(screen).includes('fct'));
  const user = { kind: 'person', isAdmin: false, permissions: { 'pmai/chat': 'view' } };
  const pmai = visibleModules(MODULES, user).find(m => m.id === 'pmai');
  assert.deepEqual(pmai.groups.flatMap(g => g.items.map(i => i.id)), ['pmai/chat']);
  assert.ok(ids({ kind: 'person', isAdmin: true, permissions: {} }).includes('pmai'));
});
