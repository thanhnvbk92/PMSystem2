// Địa chỉ API web (cổng có đăng nhập). Cổng 5000 chỉ dành cho máy FCT / LineMonitor.
// VITE_API_PORT cho phép chạy thử với backend ở cổng khác (vd. 5940).
const host = typeof window !== 'undefined' ? window.location.hostname : 'localhost';
const port = import.meta.env?.VITE_API_PORT || '5100';

export const API_ORIGIN = `http://${host}:${port}`;
