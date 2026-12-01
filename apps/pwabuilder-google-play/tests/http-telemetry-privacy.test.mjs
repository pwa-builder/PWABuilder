import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { once } from 'node:events';
import test from 'node:test';

test('Azure Monitor HTTP instrumentation redacts incoming signed URL credentials', async () => {
    process.env.OTEL_SEMCONV_STABILITY_OPT_IN = 'http';
    const require = createRequire(import.meta.url);
    const monitorRequire = createRequire(require.resolve('@azure/monitor-opentelemetry'));
    const { HttpInstrumentation } = monitorRequire('@opentelemetry/instrumentation-http');
    const { NodeTracerProvider } = monitorRequire('@opentelemetry/sdk-trace-node');
    const { InMemorySpanExporter, SimpleSpanProcessor } = monitorRequire('@opentelemetry/sdk-trace-base');
    const { SpanKind } = monitorRequire('@opentelemetry/api');
    const exporter = new InMemorySpanExporter();
    const provider = new NodeTracerProvider({
        spanProcessors: [new SimpleSpanProcessor(exporter)],
    });
    const instrumentation = new HttpInstrumentation();
    instrumentation.setTracerProvider(provider);
    instrumentation.enable();
    const http = require('node:http');
    const server = http.createServer((_request, response) => response.end('ok'));

    try {
        server.listen(0, '127.0.0.1');
        await once(server, 'listening');
        const { port } = server.address();
        await new Promise((resolve, reject) => {
            http.get(`http://127.0.0.1:${port}/?sig=test-sas-secret&X-Amz-Signature=test-aws-secret&package=public`, response => {
                response.resume();
                response.on('end', resolve);
                response.on('error', reject);
            }).on('error', reject);
        });
        await provider.forceFlush();

        const span = exporter.getFinishedSpans().find(value => value.kind === SpanKind.SERVER);
        assert.ok(span, 'The incoming request must produce a server span');
        assert.equal(typeof span.attributes['url.query'], 'string');
        assert.match(span.attributes['url.query'], /package=public/);
        assert.doesNotMatch(JSON.stringify(span.attributes), /test-sas-secret|test-aws-secret/);
    } finally {
        await new Promise((resolve, reject) => server.close(error => error ? reject(error) : resolve()));
        instrumentation.disable();
        await provider.shutdown();
    }
});
