import { api } from './api';
import { API_ORIGIN } from './origin';

const AUTH = `${API_ORIGIN}/api/auth`;
const ACC = `${API_ORIGIN}/api/accounts`;

/** Đăng nhập / đăng ký / phiên. Lỗi trả về { code, message } (message tiếng Việt). */
export const AuthApi = {
  login: (username, password) => api.post(`${AUTH}/login`, { username, password }).then(r => r.data),
  register: (data) => api.post(`${AUTH}/register`, data).then(r => r.data),
  logout: () => api.post(`${AUTH}/logout`),
  me: () => api.get(`${AUTH}/me`).then(r => r.data),
  changePassword: (oldPassword, newPassword) => api.post(`${AUTH}/change-password`, { oldPassword, newPassword }),
  permissions: () => api.get(`${AUTH}/permissions`).then(r => r.data),
};

/** Quản trị tài khoản (cần quyền accounts.manage). */
export const AccountsApi = {
  users: (status = null) => api.get(`${ACC}/users`, { params: { status: status || undefined } }).then(r => r.data),
  approve: (id, groupId) => api.post(`${ACC}/users/${id}/approve`, { groupId }),
  reject: (id) => api.post(`${ACC}/users/${id}/reject`),
  lock: (id) => api.post(`${ACC}/users/${id}/lock`),
  unlock: (id) => api.post(`${ACC}/users/${id}/unlock`),
  setGroup: (id, groupId) => api.post(`${ACC}/users/${id}/group`, { groupId }),
  resetPassword: (id) => api.post(`${ACC}/users/${id}/reset-password`).then(r => r.data.temporaryPassword),
  revoke: (id) => api.post(`${ACC}/users/${id}/revoke`),
  createScreen: (data) => api.post(`${ACC}/screens`, data).then(r => r.data),
  groups: () => api.get(`${ACC}/groups`).then(r => r.data),
  createGroup: (data) => api.post(`${ACC}/groups`, data).then(r => r.data),
  updateGroup: (id, data) => api.put(`${ACC}/groups/${id}`, data),
  deleteGroup: (id) => api.delete(`${ACC}/groups/${id}`),
  audit: (limit = 200) => api.get(`${ACC}/audit`, { params: { limit } }).then(r => r.data),
  machinePortLog: () => api.get(`${ACC}/machine-port-log`).then(r => r.data),
};

/** Thông báo lỗi để hiện cho người dùng. */
export const errorMessage = (err, fallback = 'Có lỗi xảy ra, vui lòng thử lại') =>
  err?.response?.data?.message || (err?.response ? fallback : 'Không kết nối được máy chủ');
