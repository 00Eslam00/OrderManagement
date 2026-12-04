// Shared helpers for the k6 scripts: everything goes through the gateway, like a real client.
import http from "k6/http";
import { check, fail } from "k6";

export const BASE_URL = __ENV.BASE_URL || "http://localhost:5100";
const ADMIN_EMAIL = __ENV.ADMIN_EMAIL || "admin@oms.local";
const ADMIN_PASSWORD = __ENV.ADMIN_PASSWORD || "Admin_Passw0rd!";

const json = (token) => ({
  headers: Object.assign({ "Content-Type": "application/json" }, token ? { Authorization: `Bearer ${token}` } : {}),
});

export function login(email, password) {
  const res = http.post(`${BASE_URL}/api/v1/auth/login`, JSON.stringify({ email, password }), Object.assign(json(), { tags: { name: "login" } }));
  if (res.status !== 200) fail(`login ${email}: ${res.status} ${res.body}`);
  return res.json("accessToken");
}

export const adminToken = () => login(ADMIN_EMAIL, ADMIN_PASSWORD);

export function registerCustomer(i) {
  const email = `load-${Date.now()}-${i}@k6.local`;
  const password = "Load_Passw0rd!";
  const res = http.post(`${BASE_URL}/api/v1/auth/register`, JSON.stringify({ email, password, fullName: `Load ${i}` }), Object.assign(json(), { tags: { name: "register" } }));
  if (res.status !== 201) fail(`register: ${res.status} ${res.body}`);
  return login(email, password);
}

/** A product with plenty of stock, so the test measures the system, not out-of-stock failures. */
export function stockedProduct(token, quantity) {
  const sku = `K6-${Date.now()}`;
  const product = http.post(`${BASE_URL}/api/v1/products`, JSON.stringify({ sku, name: "Load Lamp", price: 25, currency: "USD" }), json(token));
  if (product.status !== 201) fail(`product: ${product.status} ${product.body}`);
  const id = product.json("id");
  const stock = http.post(`${BASE_URL}/api/v1/stock`, JSON.stringify({ productId: id, initialQuantity: quantity }), json(token));
  if (stock.status !== 201) fail(`stock: ${stock.status} ${stock.body}`);
  return { id, name: "Load Lamp", price: 25 };
}

export function placeOrder(token, product) {
  const body = {
    shippingAddress: { street: "7 Tahrir Sq", city: "Cairo", postalCode: "11511", country: "EG" },
    lines: [{ productId: product.id, productName: product.name, unitPrice: product.price, currency: "USD", quantity: 1 }],
  };
  const params = json(token);
  params.headers["Idempotency-Key"] = `${__VU}-${__ITER}-${Date.now()}`;
  params.tags = { name: "place order" };
  const res = http.post(`${BASE_URL}/api/v1/orders`, JSON.stringify(body), params);
  check(res, { "order accepted (201)": (r) => r.status === 201 });
  return res.status === 201 ? res.json("id") : null;
}

export function getOrder(token, id) {
  return http.get(`${BASE_URL}/api/v1/orders/${id}`, Object.assign(json(token), { tags: { name: "get order" } }));
}

export function browse(term) {
  const res = http.get(`${BASE_URL}/api/v1/products?search=${term}`, { tags: { name: "browse catalog" } });
  check(res, { "catalog 200": (r) => r.status === 200 });
}
