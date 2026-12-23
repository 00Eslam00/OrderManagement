// Runs before first paint (a blocking same-origin script: the CSP forbids inline ones) so dark mode never flashes.
(function () {
  try {
    var stored = localStorage.getItem("oms.theme");
    var dark = stored === "dark" || (stored !== "light" && window.matchMedia("(prefers-color-scheme: dark)").matches);
    document.documentElement.classList.toggle("dark", dark);
  } catch (e) {}
})();
