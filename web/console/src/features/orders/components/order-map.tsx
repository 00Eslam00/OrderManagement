import "leaflet/dist/leaflet.css";
import { useEffect } from "react";
import { CircleMarker, MapContainer, Polyline, TileLayer, Tooltip, useMap } from "react-leaflet";

// The simulated couriers leave from the central Cairo warehouse (see Shipping's Warehouse).
const WAREHOUSE: [number, number] = [30.0444, 31.2357];

function FollowCourier({ position }: { position: [number, number] }) {
  const map = useMap();
  useEffect(() => {
    map.panTo(position, { animate: true });
  }, [map, position]);
  return null;
}

export default function OrderMap({ path, courier }: { path: [number, number][]; courier: [number, number] | null }) {
  const accent = getComputedStyle(document.documentElement).getPropertyValue("--primary").trim() || "#4f46e5";
  const route: [number, number][] = [WAREHOUSE, ...path];
  if (courier && (path.length === 0 || path.at(-1)?.[0] !== courier[0] || path.at(-1)?.[1] !== courier[1])) route.push(courier);

  return (
    <MapContainer center={courier ?? WAREHOUSE} zoom={12} className="h-full w-full" scrollWheelZoom={false} attributionControl>
      <TileLayer
        attribution='&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a> contributors'
        url="https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png"
      />
      <CircleMarker center={WAREHOUSE} radius={6} pathOptions={{ color: "#667085", fillColor: "#ffffff", fillOpacity: 1, weight: 2 }}>
        <Tooltip>Warehouse</Tooltip>
      </CircleMarker>
      {route.length > 1 && <Polyline positions={route} pathOptions={{ color: accent, weight: 3, dashArray: "6 6", opacity: 0.85 }} />}
      {courier && (
        <>
          <CircleMarker center={courier} radius={9} pathOptions={{ color: "#ffffff", weight: 3, fillColor: accent, fillOpacity: 1 }}>
            <Tooltip permanent direction="top" offset={[0, -8]}>
              Courier
            </Tooltip>
          </CircleMarker>
          <FollowCourier position={courier} />
        </>
      )}
    </MapContainer>
  );
}
