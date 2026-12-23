import type { BadgeTone } from "@/components/ui/badge";
import type { OrderStatus, PaymentStatus, ShipmentStatus } from "@/types/api";

// Mirrors Ordering.Domain.Orders.Order.AllowedTransitions. The saga moves orders forward; the only transition a
// person can trigger is Cancel, and the server re-checks it (a 409 if the saga got there first).
export const ALLOWED_TRANSITIONS: Record<OrderStatus, OrderStatus[]> = {
  Pending: ["StockReserved", "Cancelled", "Failed"],
  StockReserved: ["Paid", "Cancelled", "Failed"],
  Paid: ["Shipped", "Cancelled"],
  Shipped: ["Delivered"],
  Delivered: [],
  Cancelled: [],
  Failed: [],
};

export const canCancel = (status: OrderStatus) => ALLOWED_TRANSITIONS[status].includes("Cancelled");
export const isTerminal = (status: OrderStatus) => ALLOWED_TRANSITIONS[status].length === 0;
export const isInProgress = (status: OrderStatus) => !isTerminal(status);

/** The happy path, in order, for the progress stepper. */
export const FULFILLMENT_STEPS: OrderStatus[] = ["Pending", "StockReserved", "Paid", "Shipped", "Delivered"];

export const ORDER_STATUSES: OrderStatus[] = [...FULFILLMENT_STEPS, "Cancelled", "Failed"];

interface StatusMeta {
  label: string;
  tone: BadgeTone;
  description: string;
}

export const ORDER_STATUS_META: Record<OrderStatus, StatusMeta> = {
  Pending: { label: "Pending", tone: "warning", description: "Placed; waiting for stock to be reserved." },
  StockReserved: { label: "Stock reserved", tone: "info", description: "Stock is held; the payment is being authorized." },
  Paid: { label: "Paid", tone: "violet", description: "Payment authorized; a shipment is being created." },
  Shipped: { label: "Shipped", tone: "teal", description: "Handed to the courier and on its way." },
  Delivered: { label: "Delivered", tone: "success", description: "Delivered to the shipping address." },
  Cancelled: { label: "Cancelled", tone: "neutral", description: "Cancelled; any reserved stock was released and payment refunded." },
  Failed: { label: "Failed", tone: "danger", description: "Couldn't be fulfilled; see the reason." },
};

export const orderStatusMeta = (status: string): StatusMeta =>
  ORDER_STATUS_META[status as OrderStatus] ?? { label: status, tone: "neutral", description: "" };

export const PAYMENT_STATUS_META: Record<PaymentStatus, StatusMeta> = {
  Authorized: { label: "Authorized", tone: "success", description: "The amount is authorized on the payment method." },
  Declined: { label: "Declined", tone: "danger", description: "The payment provider declined the charge." },
  Refunded: { label: "Refunded", tone: "neutral", description: "The authorized amount was refunded." },
};

export const SHIPMENT_STATUS_META: Record<ShipmentStatus, StatusMeta> = {
  Created: { label: "Label created", tone: "neutral", description: "Waiting for the courier to pick it up." },
  PickedUp: { label: "Picked up", tone: "info", description: "The courier has the parcel." },
  InTransit: { label: "In transit", tone: "teal", description: "On the way to the delivery address." },
  Delivered: { label: "Delivered", tone: "success", description: "Delivered." },
};

export const paymentStatusMeta = (status: string): StatusMeta =>
  PAYMENT_STATUS_META[status as PaymentStatus] ?? { label: status, tone: "neutral", description: "" };

export const shipmentStatusMeta = (status: string): StatusMeta =>
  SHIPMENT_STATUS_META[status as ShipmentStatus] ?? { label: status, tone: "neutral", description: "" };
