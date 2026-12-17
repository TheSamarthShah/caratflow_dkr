// Dev only (`ng serve`): the browser talks to https://localhost:4200 for both the app and /api, so the
// HttpOnly refresh cookie is same-origin, exactly as behind NGINX in production. The dev server forwards
// /api to the API. Point it elsewhere with CF_API_URL (e.g. the docker compose API on http://localhost:5000).
export default {
  '/api': {
    target: process.env.CF_API_URL ?? 'http://localhost:5050',
    secure: false,
    changeOrigin: false,
  },
};
