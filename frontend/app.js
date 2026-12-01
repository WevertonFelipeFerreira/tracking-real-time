import { createTrackingSession } from "./tracking.js";

const card = document.querySelector(".tracking-card");
const status = document.querySelector("#tracking-status");
const detail = document.querySelector("#tracking-detail");
const connection = document.querySelector("#connection-indicator");
const mapRegion = document.querySelector("#map-region");
const mapElement = document.querySelector("#tracking-map");
const centerButton = document.querySelector("#center-tracking");
const tileWarning = document.querySelector("#tile-warning");
const lastUpdate = document.querySelector("#last-update");
const lastUpdateTime = document.querySelector("#last-update-time");
const timeFormat = new Intl.DateTimeFormat("pt-BR", { dateStyle: "short", timeStyle: "medium" });
const messages = {
  loading: ["Carregando pedido…", "Aguarde enquanto buscamos a posição do seu pedido."],
  active: ["A caminho", "Acompanhe a posição da sua entrega.", "Conectado"],
  stale: ["A caminho", "O mapa mostra a última posição recebida.", "Reconectando…"],
  unavailable: ["Acompanhamento indisponível", "Tentaremos conectar novamente em instantes."],
  closed: ["Seu pedido chegou!", "A entrega foi concluída."],
  "not-found": ["Pedido não encontrado", "Confira o link de acompanhamento."],
  error: ["Não foi possível acompanhar o pedido", "Tente abrir o link novamente."]
};

let map;
let courierMarker;
let destinationMarker;

function showState(state) {
  if (card.dataset.state === state) return;
  const [title, description, indicator] = messages[state];
  card.dataset.state = state;
  status.textContent = title;
  detail.textContent = description;
  connection.textContent = indicator ?? "";
  connection.hidden = !indicator;
}

function centerTrackingMap() {
  if (!map) return;
  const courier = courierMarker.getLatLng();
  const destination = destinationMarker.getLatLng();
  if (courier.equals(destination, 0)) {
    map.setView(courier, 16);
  } else {
    map.fitBounds([courier, destination], { maxZoom: 16, padding: [36, 36] });
  }
}

function createMarker(position, className, title) {
  const leaflet = window.L;
  return leaflet.marker(position, {
    icon: leaflet.divIcon({ className, iconSize: [22, 22] }),
    keyboard: false,
    title
  }).addTo(map);
}

function initializeMap(courier, destination) {
  const leaflet = window.L;
  mapRegion.hidden = false;
  mapElement.hidden = false;
  map = leaflet.map(mapElement, { attributionControl: false });
  leaflet.control.attribution({ prefix: false }).addTo(map);
  courierMarker = createMarker(courier, "courier-marker", "Entregador");
  destinationMarker = createMarker(destination, "destination-marker", "Destino");

  // Only tile images send an origin referrer. The tracking URL stays private.
  const tiles = leaflet.tileLayer("https://tile.openstreetmap.org/{z}/{x}/{y}.png", {
    attribution: '© <a href="https://www.openstreetmap.org/copyright" rel="noreferrer">OpenStreetMap</a> contributors',
    maxZoom: 19,
    referrerPolicy: "origin",
    updateWhenIdle: true,
    keepBuffer: 1
  });
  let tileFailed = false;
  tiles.on("loading", () => { tileFailed = false; });
  tiles.on("tileerror", () => {
    tileFailed = true;
    tileWarning.hidden = false;
  });
  tiles.on("load", () => { tileWarning.hidden = !tileFailed; });
  tiles.addTo(map);
  centerTrackingMap();
}

function renderSnapshot(snapshot) {
  const { coordinates, targetAddress } = snapshot;
  const courier = [coordinates.latitude, coordinates.longitude];
  const destination = [targetAddress.latitude, targetAddress.longitude];
  if (map) {
    courierMarker.setLatLng(courier);
    destinationMarker.setLatLng(destination);
  } else {
    initializeMap(courier, destination);
  }
  const updatedAt = new Date(coordinates.time);
  lastUpdateTime.dateTime = updatedAt.toISOString();
  lastUpdateTime.textContent = timeFormat.format(updatedAt);
  lastUpdate.hidden = false;
}

function clearTrackingMap() {
  map?.remove();
  map = undefined;
  courierMarker = undefined;
  destinationMarker = undefined;
  mapElement.hidden = true;
  mapRegion.hidden = true;
  tileWarning.hidden = true;
  lastUpdate.hidden = true;
  lastUpdateTime.removeAttribute("datetime");
  lastUpdateTime.textContent = "";
}

centerButton.addEventListener("click", centerTrackingMap);
const session = createTrackingSession(window.location, {
  show: showState,
  render: renderSnapshot,
  clear: clearTrackingMap
});
window.addEventListener("pagehide", () => session.suspend());
window.addEventListener("pageshow", (event) => {
  if (event.persisted) session.resume();
});
session.resume();
