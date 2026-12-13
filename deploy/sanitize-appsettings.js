#!/usr/bin/env node
// Produces the appsettings.json that ships in a release: development secrets and endpoints are blanked so a
// missing setting fails loudly at startup instead of pointing at someone's dev server.
// Usage: node sanitize-appsettings.js <in.json> <out.json> <SelfHost|MultiTenant>
// Exits 1 (and writes nothing) if a secret-looking value survives sanitizing, so a new secret added to
// appsettings.json cannot reach a release unnoticed.
const fs = require('fs');

const [, , inPath, outPath, edition] = process.argv;
if (!inPath || !outPath || !['SelfHost', 'MultiTenant'].includes(edition)) {
  console.error('Usage: node sanitize-appsettings.js <in.json> <out.json> <SelfHost|MultiTenant>');
  process.exit(2);
}

const SECRET_PATH = /(apikey|secret|password|license|connectionstring|certificate|encryptionkey)/i;
// Not secrets by name, but dev values that must not ship.
const BLANK_PATHS = new Set([
  'Cursor:McpPublicBaseUrl',
  'LlmEnrichment:AzureOpenAI:Endpoint',
  'SemanticSearch:AzureOpenAI:Endpoint',
  'ADServerName', 'ADUser',
  'Saml:EndPoint', 'Saml:Issuer', 'Saml:AuthenticationCallBackUrl',
]);
const REMOVE_PATHS = new Set(['ConnectionStrings:AuditDb', 'AppDeployMode']);
const KEEP_AS_IS = (value) => value === '' || value === 'SET_VIA_ENVIRONMENT';

const cfg = JSON.parse(fs.readFileSync(inPath, 'utf8').replace(/^﻿/, ''));
const blanked = [];

function walk(obj, prefix) {
  for (const key of Object.keys(obj)) {
    const p = prefix ? `${prefix}:${key}` : key;
    if (REMOVE_PATHS.has(p)) { delete obj[key]; blanked.push(`${p} (removed)`); continue; }
    const v = obj[key];
    if (p === 'ApiSources:Sources') { obj[key] = []; blanked.push(`${p} (emptied)`); continue; }
    if (v && typeof v === 'object' && !Array.isArray(v)) { walk(v, p); continue; }
    if (typeof v === 'string' && !KEEP_AS_IS(v) && (SECRET_PATH.test(p) || BLANK_PATHS.has(p))) {
      obj[key] = '';
      blanked.push(p);
    }
  }
}
walk(cfg, '');

cfg.Deployment = { DatabaseMode: edition === 'SelfHost' ? 'SingleDatabase' : 'SplitDatabase' };

const logfile = cfg.NLog && cfg.NLog.targets && cfg.NLog.targets.logfile;
if (logfile && typeof logfile.fileName === 'string')
  logfile.fileName = logfile.fileName.replace('${basedir}/logs/', '${gdc:item=AppLogDir}/');

// Verify: nothing secret-looking is left.
const leaks = [];
(function check(obj, prefix) {
  for (const key of Object.keys(obj)) {
    const p = prefix ? `${prefix}:${key}` : key;
    const v = obj[key];
    if (v && typeof v === 'object') { check(v, p); continue; }
    if (typeof v !== 'string' || KEEP_AS_IS(v)) continue;
    if (SECRET_PATH.test(p) || /password\s*=/i.test(v) || /\bsk-[A-Za-z0-9_-]{16,}/.test(v) || BLANK_PATHS.has(p))
      leaks.push(p);
  }
})(cfg, '');
if (leaks.length) {
  console.error('Refusing to write: secret-looking values remain in: ' + leaks.join(', '));
  process.exit(1);
}

fs.writeFileSync(outPath, JSON.stringify(cfg, null, 2) + '\n');
console.log(`sanitized ${blanked.length} value(s); Deployment:DatabaseMode=${cfg.Deployment.DatabaseMode}`);
blanked.forEach((b) => console.log('  - ' + b));
