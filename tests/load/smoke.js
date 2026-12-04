// Smoke: one user, a handful of iterations. Proves a deployment works end to end; CI runs it after deploying.
//   docker run --rm -i -e BASE_URL=http://host.docker.internal:5100 -v ${PWD}/tests/load:/scripts grafana/k6:1.4.2 run /scripts/smoke.js
import { sleep } from "k6";
import { adminToken, browse, getOrder, placeOrder, registerCustomer, stockedProduct } from "./lib.js";

export const options = {
  vus: 1,
  iterations: 3,
  thresholds: {
    http_req_failed: ["rate==0"],
    checks: ["rate==1"],
  },
};

export function setup() {
  const admin = adminToken();
  return { product: stockedProduct(admin, 100), token: registerCustomer(0) };
}

export default function ({ product, token }) {
  browse("lamp");
  const id = placeOrder(token, product);
  for (let i = 0; i < 20 && id; i++) {
    const status = getOrder(token, id).json("status");
    if (status === "Shipped" || status === "Delivered") return;
    sleep(0.5);
  }
  throw new Error(`order ${id} did not ship`);
}
