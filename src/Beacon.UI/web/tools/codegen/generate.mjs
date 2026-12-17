// Writes src/api/generated/beacon-api.ts from openapi.json (the snapshot OpenApiSnapshotTests keeps equal to the
// document the API serves). Run it with `npm run codegen` in src/Beacon.UI/web.
import { readFile, writeFile } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';
import openapiTS, { astToString } from 'openapi-typescript';

const input = new URL('../../openapi.json', import.meta.url);
const output = new URL('../../src/api/generated/beacon-api.ts', import.meta.url);

// The API accepts a number written as a string, so the document types every number as number or string
// (`"type": ["integer", "string"]` with a pattern). It always sends numbers, and the app always sends numbers: the
// generated types say number only.
function numbersOnly(node) {
  if (Array.isArray(node)) {
    node.forEach(numbersOnly);
    return;
  }
  if (node === null || typeof node !== 'object') {
    return;
  }
  if (Array.isArray(node.type) && node.type.includes('string') && node.type.some((x) => x === 'integer' || x === 'number')) {
    const types = node.type.filter((x) => x !== 'string');
    node.type = types.length === 1 ? types[0] : types;
    delete node.pattern;
  }
  Object.values(node).forEach(numbersOnly);
}

const document = JSON.parse(await readFile(input, 'utf8'));
numbersOnly(document);

// defaultNonNullable off: a request field with a default stays optional, as the API reads it.
const ast = await openapiTS(document, {
  enum: true,
  rootTypes: true,
  rootTypesNoSchemaPrefix: true,
  defaultNonNullable: false,
});
const header = '/**\n * Generated from openapi.json by `npm run codegen`. Do not edit.\n */\n\n';
await writeFile(output, header + astToString(ast));
console.log(`wrote ${fileURLToPath(output)}`);
