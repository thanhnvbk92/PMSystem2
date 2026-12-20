// Quyền của người đang đăng nhập (me từ GET /api/auth/me): { isAdmin, permissions: { key: 'view'|'edit' } }.
// Chỉ để ẩn/hiện giao diện — backend luôn tự kiểm tra lại.

const level = (me, key) => {
  if (!me) return 0;
  if (me.isAdmin) return 2;
  const l = me.permissions?.[key];
  return l === 'edit' ? 2 : l === 'view' ? 1 : 0;
};

export const canView = (me, pageId) => level(me, pageId) >= 1;
export const canEdit = (me, pageId) => level(me, pageId) >= 2;

/** Quyền đặc biệt (machine.control, accounts.manage) chỉ có ở mức Sửa. */
export const hasSpecial = (me, key) => level(me, key) >= 2;

/** Module chỉ giữ trang được xem; bỏ nhóm/module rỗng. Module có `requires` cần quyền đặc biệt đó;
 *  module `screenHidden` không hiện với tài khoản màn hình. */
export const visibleModules = (modules, me) =>
  modules
    .filter(m => !m.requires || hasSpecial(me, m.requires))
    .filter(m => !(m.screenHidden && me?.kind === 'screen'))
    .map(m => ({
      ...m,
      groups: m.groups
        .map(g => ({ ...g, items: g.items.filter(i => (m.requires ? true : canView(me, i.id))) }))
        .filter(g => g.items.length > 0),
    }))
    .filter(m => m.groups.length > 0);

/** Trang đầu tiên được xem (trang mặc định sau đăng nhập), null nếu không có. */
export const firstAllowedTab = (modules, me) => {
  for (const m of visibleModules(modules, me)) {
    for (const g of m.groups) {
      if (g.items.length > 0) return g.items[0].id;
    }
  }
  return null;
};

/** Trang `tab` có xem được không (kể cả trang của module có `requires`). */
export const canOpenTab = (modules, me, tab) =>
  visibleModules(modules, me).some(m => m.groups.some(g => g.items.some(i => i.id === tab)));
