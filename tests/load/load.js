// Load: browsing and checkout together at a steady arrival rate, with service-level thresholds.
// The gateway's rate limits (100/min per user, 10 logins/min per address) would throttle the test itself, so lift
// them first: GATEWAY_PER_USER_LIMIT / GATEWAY_AUTH_LIMIT, then "docker compose up -d gateway" (README "Hardening").
//   docker run --rm -i -e BASE_URL=http://host.docker.internal:5100 -v ${PWD}/tests/load:/scripts grafana/k6:1.4.2 run /scripts/load.js
import { sleep } from "k6";
import { Counter, Trend } from "k6/metrics";
import { adminToken, browse, getOrder, placeOrder, registerCustomer, stockedProduct } from "./lib.js";

const CUSTOMERS = Number(__ENV.CUSTOMERS || 20);
const ORDER_RATE = Number(__ENV.ORDER_RATE || 5); // orders per second
const BROWSE_RATE = Number(__ENV.BROWSE_RATE || 30); // catalog searches per second
const DURATION = __ENV.DURATION || "2m";

const timeToShipped = new Trend("order_time_to_shipped", true);
const ordersNotShipped = new Counter("orders_not_shipped");

export const options = {
  scenarios: {
    browse: {
      executor: "constant-arrival-rate", exec: "browsing", rate: BROWSE_RATE, timeUnit: "1s", duration: DURATION,
      preAllocatedVUs: 20, maxVUs: 100,
    },
    checkout: {
      executor: "constant-arrival-rate", exec: "checkout", rate: ORDER_RATE, timeUnit: "1s", duration: DURATION,
      preAllocatedVUs: 20, maxVUs: 200,
    },
  },
  // The service levels this deployment promises (docs/runbook.md).
  thresholds: {
    http_req_failed: ["rate<0.01"],
    "http_req_duration{name:browse catalog}": ["p(95)<300"],
    "http_req_duration{name:place order}": ["p(95)<500"],
    order_time_to_shipped: ["p(95)<10000"], // reserve, pay and ship through RabbitMQ and the outbox
    orders_not_shipped: ["count==0"],
  },
};

export function setup() {
  const admin = adminToken();
  const product = stockedProduct(admin, 1000000);
  const tokens = [];
  for (let i = 0; i < CUSTOMERS; i++) tokens.push(registerCustomer(i));
  return { product, tokens };
}

export function browsing() {
  browse(["lamp", "desk", "load", "chair"][__ITER % 4]);
}

export function checkout({ product, tokens }) {
  const token = tokens[(__VU + __ITER) % tokens.length];
  const started = Date.now();
  const id = placeOrder(token, product);
  if (!id) return;
  for (let i = 0; i < 60; i++) {
    sleep(0.5);
    const status = getOrder(token, id).json("status");
    if (status === "Shipped" || status === "Delivered") {
      timeToShipped.add(Date.now() - started);
      return;
    }
    if (status === "Failed" || status === "Cancelled") break;
  }
  ordersNotShipped.add(1);
}
