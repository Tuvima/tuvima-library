// Compile a private offline preview against an adjacent Social checkout.
const fs = require("node:fs"),
    path = require("node:path");
const web = path.resolve(process.argv[2] || "../tuvima-social/apps/web");
const out = path.resolve(process.argv[3] || ".tmp/worlds/Worlds.html");
const read = (p) => fs.readFileSync(path.join(web, p), "utf8");
const data = (p, type) =>
    "data:" + type + ";base64," + fs.readFileSync(p).toString("base64");
async function build(admin = false) {
    const dest = admin
        ? path.join(path.dirname(out), "Worlds-admin.html")
        : out;
    const { rolldown } = require(path.join(web, "node_modules/rolldown"));
    const bundle = await rolldown({
        input: path.join(__dirname, admin ? "Admin.jsx" : "Worlds.jsx"),
        platform: "browser",
        resolve: {
            alias: {
                "@social": path.join(web, "src/components"),
                react: path.join(web, "node_modules/react"),
                "react-dom": path.join(web, "node_modules/react-dom"),
            },
        },
        transform: {
            jsx: "react-jsx",
            define: { "process.env.NODE_ENV": '"production"' },
        },
    });
    const { output } = await bundle.generate({ format: "iife", minify: true });
    await bundle.close();
    const theme = fs
        .readdirSync(path.join(web, "public/themes"))
        .find((x) => x.endsWith(".css"));
    let css = [
        "src/app/tokens.css",
        "public/themes/" + theme,
        "src/app/globals.css",
        "src/app/strip.css",
    ]
        .map(read)
        .join("\n");
    for (const [name, file] of [
        ["Inter", "InterVariable-Core"],
        ["Inter", "InterVariable-Latin"],
        ["Tuvima Sans", "TuvimaSans-SemiBold"],
    ]) {
        css +=
            '\n@font-face{font-family:"' +
            name +
            '";font-weight:100 900;src:url("' +
            data(
                path.join(web, "src/app/fonts", file + ".woff2"),
                "font/woff2",
            ) +
            '")}';
    }
    css += fs
        .readFileSync(path.join(__dirname, "worlds.css"), "utf8")
        .replaceAll("ship.webp", () =>
            data(path.join(__dirname, "ship.webp"), "image/webp"),
        );
    for (const file of ["panels.webp", "portraits.webp"]) {
        const url = data(path.join(__dirname, file), "image/webp");
        css = css.replaceAll(file, () => url);
    }
    const js = output[0].code
        .replaceAll("/tuvima-logo-mark.svg", () =>
            data(
                path.join(web, "public/tuvima-logo-mark.svg"),
                "image/svg+xml",
            ),
        )
        .replaceAll("</script", "<\\/script");
    fs.mkdirSync(path.dirname(out), { recursive: true });
    fs.writeFileSync(
        dest,
        '<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Worlds · ' +
            (admin ? "Administration" : "The Expanse") +
            " — Social preview</title><style>" +
            css +
            "\n/*" +
            [
                "src/app/fonts/Inter-OFL.txt",
                "src/app/fonts/OFL.txt",
                "node_modules/react/LICENSE",
                "node_modules/react-dom/LICENSE",
                "node_modules/scheduler/LICENSE",
            ]
                .map(read)
                .join("\n") +
            '*/</style><body><div id="root"></div><script>' +
            js +
            "</script></body></html>",
    );
    console.log(dest);
}
build()
    .then(() => build(true))
    .catch((e) => {
        console.error(e);
        process.exitCode = 1;
    });
