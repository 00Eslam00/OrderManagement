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

export function OrderMap({ path }: { path: [number, number][] }) {
  const courier = path.at(-1);

  return (
    <MapContainer center={courier ?? WAREHOUSE} zoom={12} className="map" scrollWheelZoom={false}>
      <TileLayer
        attribution='&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a> contributors'
        url="https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png"
      />
      <CircleMarker center={WAREHOUSE} radius={6} pathOptions={{ color: "#64748b" }}>
        <Tooltip>Warehouse</Tooltip>
      </CircleMarker>
      {path.length > 0 && <Polyline positions={[WAREHOUSE, ...path]} pathOptions={{ color: "#2563eb", dashArray: "6 6" }} />}
      {courier && (
        <>
          <CircleMarker center={courier} radius={9} pathOptions={{ color: "#2563eb", fillOpacity: 0.9 }}>
            <Tooltip permanent direction="top">Courier</Tooltip>
          </CircleMarker>
          <FollowCourier position={courier} />
        </>
      )}
    </MapContainer>
  );
}
