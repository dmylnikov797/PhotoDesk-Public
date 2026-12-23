"use strict";
const ru = new URLSearchParams(location.search).get("lang") === "ru";
document.documentElement.lang = ru ? "ru" : "en";
const mobile = location.hostname === "mobile.invalid";
let area = [];
window.areaIds = () => area.join(",");
function send(message) {
    if (!mobile) return window.chrome.webview.postMessage(message);
    const value = message.type === "area" ? area.length : message.id ?? message.count ?? "";
    fetch("/msg/" + message.type + "/" + encodeURIComponent(value)).catch(() => {});
}
const thumb = id => mobile ? "/thumbs/" + id : "https://thumbs.invalid/thumbs/" + id;
const tile = id => `<div class="thumb" style="background-image:url('${thumb(id)}')"></div>`;
const map = L.map("map", {zoomControl:false,attributionControl:false,worldCopyJump:true,maxZoom:19}).setView([0,0],1);
L.control.zoom({zoomInTitle:ru?"Приблизить":"Zoom in",zoomOutTitle:ru?"Отдалить":"Zoom out"}).addTo(map);
const land = L.geoJSON({type:"MultiPolygon",coordinates:window.worldPolygons},{
    interactive:false,style:{weight:1,color:"#9db0ba",fillColor:"#f8faf5",fillOpacity:1}
}).addTo(map);
const button = document.getElementById("source");
const offlineLabel = ru ? "Загрузить OpenStreetMap · передаются видимая область и IP" : "Load OpenStreetMap · shares visible area and IP";
button.textContent = offlineLabel;
let tiles;
button.onclick = () => {
    if (tiles) {
        tiles.remove();
        tiles = null;
        land.addTo(map);
        button.textContent = offlineLabel;
    } else {
        land.remove();
        tiles = L.tileLayer("https://tile.openstreetmap.org/{z}/{x}/{y}.png",{maxZoom:19}).addTo(map);
        button.textContent = ru ? "© Участники OpenStreetMap · Отключить" : "© OpenStreetMap contributors · Go offline";
    }
};
        const cluster = L.markerClusterGroup({
            showCoverageOnHover: false,
            maxClusterRadius: 64,
            iconCreateFunction: c => L.divIcon({
                className: '',
                html: `<div class="cluster">${tile(c.getAllChildMarkers()[0].options.id)}<span class="count">${c.getChildCount()}</span></div>`,
                iconSize: [44, 44],
                iconAnchor: [22, 22],
            }),
        });
        map.addLayer(cluster);

        let points = [];

        // Tell the app which photos are inside the visible area (debounced while panning).
        let timer;
        function reportArea() {
            const bounds = map.getBounds();
            area = points.filter(p => bounds.contains([p[1], p[2]])).map(p => p[0]);
            send({ type: 'area', ids: area });
        }
        map.on('moveend', () => { clearTimeout(timer); timer = setTimeout(reportArea, 250); });


function show(data) {
    points = data.filter(p => /^[0-9a-f-]{8,64}$/i.test(p[0]) && Number.isFinite(p[1]) && Number.isFinite(p[2]));
            const markers = points.map(p => {
                const marker = L.marker([p[1], p[2]], {
                    id: p[0],
                    icon: L.divIcon({ className: '', html: tile(p[0]), iconSize: [44, 44], iconAnchor: [22, 22] }),
                });
                marker.on('click', () => send({ type: 'open', id: p[0] }));
                return marker;
            });
            cluster.clearLayers();
            cluster.addLayers(markers);
            if (markers.length)
                map.fitBounds(cluster.getBounds(), { padding: [40, 40] });

    if (mobile) send({type:"ready",count:points.length});
    reportArea();
}
if (mobile) {
    fetch("/points.json").then(res => res.json()).then(show).catch(() => send({type:"error"}));
} else {
    window.chrome.webview.addEventListener("message", e => {
        if (e.data.type === "points") show(e.data.points);
    });
    send({type:"ready"});
}
