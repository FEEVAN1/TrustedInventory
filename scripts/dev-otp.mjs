// Development only: prints the current one-time code of the SYNTHETIC users (alice, quinn, bob, platform-admin, billing-operator,
// super-admin), computed from TI_DEV_OTP_SECRET in .env exactly as the API's seeded authenticators do (RFC 6238: SHA-1, 30 s, 6 digits
// over the seed's bytes). Real accounts set up their own authenticator; this never applies to them.
// Usage, from the repository folder:  node scripts/dev-otp.mjs
import { createHmac } from "node:crypto";
import { readFileSync } from "node:fs";

const env = readFileSync(new URL("../.env", import.meta.url), "utf8");
const seed = /^TI_DEV_OTP_SECRET=(.*)$/m.exec(env)?.[1]?.trim().replace(/^["']|["']$/g, "");
if (!seed) {
  console.error("TI_DEV_OTP_SECRET is not set in .env.");
  process.exit(1);
}

const now = Date.now();
const counter = Buffer.alloc(8);
counter.writeBigUInt64BE(BigInt(Math.floor(now / 30_000)));
const h = createHmac("sha1", Buffer.from(seed, "utf8")).update(counter).digest();
const o = h[h.length - 1] & 0xf;
const code = String((h.readUInt32BE(o) & 0x7fffffff) % 1_000_000).padStart(6, "0");
const left = 30 - Math.floor((now % 30_000) / 1000);
console.log(`${code}  (valid for ${left} more seconds; a code is accepted once per account)`);
