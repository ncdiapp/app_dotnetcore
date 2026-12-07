/**
 * Dev-only: CRA → AppAI.Web. Client still calls same-origin /appai/* (same as Live).
 * Overrides package.json "proxy" when present.
 * Longer timeouts so large multipart uploads (JSON import ~50MB+) match Live capacity.
 */
const { createProxyMiddleware } = require('http-proxy-middleware');

const API_TARGET = process.env.REACT_APP_API_ORIGIN || 'http://localhost:52740';

module.exports = function setupProxy(app) {
  app.use(
    '/appai',
    createProxyMiddleware({
      target: API_TARGET,
      changeOrigin: true,
      ws: true,
      // 0 = no timeout (default ~2 minutes can abort large uploads)
      timeout: 0,
      proxyTimeout: 0,
    }),
  );
};
