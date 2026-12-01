# Vendored front-end libraries

Served from `wwwroot/lib` – **no CDN** (ARCHITECTURE §3, ADR-003). Only the files the app references are kept
(minified bundle + source map, licence). Update by downloading the package from npm (`npm pack <name>@<version>`),
copying the same files, and updating this table in the same commit. Check the release notes for breaking changes
and re-run the screenshot review (`scripts/screenshot.ps1`).

| Library | Version | Licence | Files | Used by |
|---------|---------|---------|-------|---------|
| [Bootstrap](https://getbootstrap.com/) | 5.3.9 | MIT | `bootstrap/dist/css/bootstrap.min.css`, `bootstrap/dist/js/bootstrap.bundle.min.js` (incl. Popper) | `_Layout` |
| [Bootstrap Icons](https://icons.getbootstrap.com/) | 1.13.2 | MIT | `bootstrap-icons/font/bootstrap-icons.min.css` + `font/fonts/*.woff2/.woff` | `_Layout` (`<i class="bi bi-…">`) |
| [Chart.js](https://www.chartjs.org/) | 4.6.2 | MIT | `chart.js/dist/chart.umd.min.js` (+ `.map`), `chart.js/LICENSE.md` | `Admin/Dashboard` (`js/dashboard.js`) |
| [jQuery](https://jquery.com/) | 3.7.1 | MIT | `jquery/dist/*` | client-side validation only |
| [jQuery Validation](https://jqueryvalidation.org/) | 1.21.0 | MIT | `jquery-validation/dist/*` | `_ValidationScriptsPartial` |
| [jQuery Validation Unobtrusive](https://github.com/aspnet/jquery-validation-unobtrusive) | 4.0.0 | Apache-2.0 | `jquery-validation-unobtrusive/dist/*` | `_ValidationScriptsPartial` |
