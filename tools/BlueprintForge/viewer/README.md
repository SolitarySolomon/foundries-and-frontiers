# Blueprint viewer

A one-page 3D viewer for every spec in `../specs`, published as the "Village Blueprint Viewer"
artifact. Flat colours, no game textures. Roof slopes, ridges and corner pieces are drawn
to the proportions of the game's own shapes (`assets/survival/shapes/block/roofing`).

    node tools/BlueprintForge/viewer/gen.js tools/BlueprintForge/specs viewer-data.js
    node -e "const fs=require('fs');fs.writeFileSync('viewer.html',fs.readFileSync('tools/BlueprintForge/viewer/template.html','utf8').replace('/*DATA*/',()=>fs.readFileSync('viewer-data.js','utf8')))"

Then republish `viewer.html` to the artifact. `#<code>` opens one building, `#sheet` or
`#sheet-<prefix>` draws a contact sheet of all of them.

## With the game's textures, locally

    node tools/BlueprintForge/viewer/serve-local.js [path-to-Vintagestory]

then open http://127.0.0.1:8765/. The page is rebuilt from the specs on every reload, and
the block textures are read at view time from your own install (default `D:/Vintagestory`).
They are Anego Studios' assets and are never copied into the page, which is why the published
artifact stays in flat colours: it is built with no `TEXBASE`, and only this local server
sets one.
