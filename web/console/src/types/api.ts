// TypeScript mirrors of the backend's DTOs. Property names are exactly what the services serialize (camelCase),
// so no mapping layer is needed. Enums arrive as strings (JsonStringEnumConverter).

export interface PagedResult<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
  hasNextPage: boolean;
}

// ---------- Identity ----------

export type Role = "customer" | "support" | "admin";
export const ROLES: readonly Role[] = ["customer", "support", "admin"];

export interface TokenPair {
  accessToken: string;
  accessTokenExpiresAt: string;
  refreshToken: string;
  refreshTokenExpiresAt: string;
}

export interface UserProfile {
  id: string;
  email: string;
  fullName: string;
  roles: string[];
}

// ---------- Ordering ----------

/** Ordering.Domain.Orders.OrderStatus */
export type OrderStatus = "Pending" | "StockReserved" | "Paid" | "Shipped" | "Delivered" | "Cancelled" | "Failed";

export interface ShippingAddress {
  street: string;
  city: string;
  postalCode: string;
  country: string;
}

export interface OrderLine {
  productId: string;
  productName: string;
  unitPrice: number;
  quantity: number;
  lineTotal: number;
}

export interface OrderDetails {
  id: string;
  customerId: string;
  status: OrderStatus;
  statusReason: string | null;
  totalAmount: number;
  currency: string;
  shippingAddress: ShippingAddress;
  lines: OrderLine[];
  placedAt: string;
  updatedAt: string;
}

export interface OrderSummary {
  id: string;
  status: OrderStatus;
  totalAmount: number;
  currency: string;
  itemCount: number;
  placedAt: string;
  updatedAt: string;
}

export interface PlaceOrderLine {
  productId: string;
  productName: string;
  unitPrice: number;
  currency: string;
  quantity: number;
}

export interface PlaceOrderRequest {
  shippingAddress: ShippingAddress;
  lines: PlaceOrderLine[];
}

// ---------- Catalog ----------

export interface Product {
  id: string;
  sku: string;
  name: string;
  description: string | null;
  price: number;
  currency: string;
  isActive: boolean;
  updatedAt: string;
}

export interface CreateProductRequest {
  sku: string;
  name: string;
  description: string | null;
  price: number;
  currency: string;
}

export type UpdateProductRequest = Omit<CreateProductRequest, "sku">;

// ---------- Inventory ----------

export interface Reservation {
  orderId: string;
  quantity: number;
  reservedAt: string;
  expiresAt: string;
}

export interface StockItem {
  productId: string;
  quantityOnHand: number;
  quantityReserved: number;
  quantityAvailable: number;
  reservations: Reservation[];
  updatedAt: string;
}

// ---------- Payment ----------

/** Payment.Api.Domain.PaymentStatus */
export type PaymentStatus = "Authorized" | "Declined" | "Refunded";

export interface Payment {
  id: string;
  orderId: string;
  amount: number;
  currency: string;
  status: PaymentStatus;
  declineReason: string | null;
  createdAt: string;
  updatedAt: string;
}

// ---------- Shipping ----------

/** Shipping.Api.Domain.ShipmentStatus */
export type ShipmentStatus = "Created" | "PickedUp" | "InTransit" | "Delivered";

export interface ShipmentItem {
  productId: string;
  productName: string;
  quantity: number;
}

export interface Shipment {
  id: string;
  orderId: string;
  trackingNumber: string;
  status: ShipmentStatus;
  progress: number;
  currentLatitude: number;
  currentLongitude: number;
  city: string;
  country: string;
  items: ShipmentItem[];
  createdAt: string;
  deliveredAt: string | null;
}
