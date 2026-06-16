import { createReport } from "docx-templates";
import yargs from "yargs/yargs";
import { hideBin } from "yargs/helpers";
import fs from "fs";
import path from "path";
import { normalizeDocxOoxml } from "./normalize-ooxml.js";

const argv = yargs(hideBin(process.argv))
    .option("input", {
        alias: "i",
        type: "string",
        description: "Path to the input DOCX template",
        demandOption: true,
    })
    .option("output", {
        alias: "o",
        type: "string",
        description: "Path to save the output DOCX file",
        demandOption: true,
    })
    .help()
    .alias("help", "h")
    .argv;

let inputData = "";

process.stdin.setEncoding("utf8");

process.stdin.on("data", (chunk) => {
    inputData += chunk;
});

process.stdin.on("end", async () => {
    let renderData;

    try {
        renderData = JSON.parse(inputData);
    } catch (error) {
        console.error("Error: Invalid JSON provided from standard input.");
        console.error(error.message);
        process.exit(1);
    }

    try {
        const inputPath = path.resolve(process.cwd(), argv.input);
        const outputPath = path.resolve(process.cwd(), argv.output);

        const template = fs.readFileSync(inputPath);

        const report = await createReport({
            template,
            data: renderData,
            cmdDelimiter: ["{", "}"],
            noSandbox: true,
        });
        const normalizedReport = normalizeDocxOoxml(report);
        fs.writeFileSync(outputPath, normalizedReport);

    } catch (error) {
        console.error("An error occurred during document generation:");
        console.error(error);
        process.exit(1);
    }
});
