import { Bench } from 'tinybench';
import { encode as toonEncode, decode as toonDecode } from '@toon-format/toon';
import {
  AxonBinarySerializer,
  AxonParser,
  AxonSerializer,
  AxonType,
} from './axon.js';

interface TestData {
  id: number;
  name: string;
  email: string;
  age: number;
  active: boolean;
  balance: number;
  createdAt: string;
}

interface SimpleData {
  id: number;
  name: string;
  value: number;
}

const compiledTestDataCodec = AxonSerializer.compileCodec<TestData>('TestData', [
  { name: 'id', type: AxonType.Integer, isNullable: false },
  { name: 'name', type: AxonType.String, isNullable: false },
  { name: 'email', type: AxonType.String, isNullable: false },
  { name: 'age', type: AxonType.Integer, isNullable: false },
  { name: 'active', type: AxonType.Boolean, isNullable: false },
  { name: 'balance', type: AxonType.Float, isNullable: false },
  { name: 'createdAt', type: AxonType.String, isNullable: false },
]);

function generateTestData(count: number): TestData[] {
  const data: TestData[] = [];
  const baseDate = new Date('2024-01-01T00:00:00.000Z');

  for (let i = 0; i < count; i++) {
    data.push({
      id: i + 1,
      name: `User${i}`,
      email: `user${i}@example.com`,
      age: 20 + (i % 50),
      active: i % 2 === 0,
      balance: Math.round(((i * 9301 + 49297) % 233280) / 23.328 * 100) / 100,
      createdAt: new Date(baseDate.getTime() + i * 86400000).toISOString(),
    });
  }

  return data;
}

function generateSimpleData(count: number): SimpleData[] {
  const data: SimpleData[] = [];

  for (let i = 0; i < count; i++) {
    data.push({
      id: i + 1,
      name: `Item${i}`,
      value: Math.round(((i * 9301 + 49297) % 233280) / 233.28 * 100) / 100,
    });
  }

  return data;
}

describe('Performance Benchmarks with tinybench', () => {
  describe('Serialization Performance', () => {
    const testSizes = [100, 1000, 5000];

    for (const size of testSizes) {
      it(`should benchmark serialization with ${size} records`, async () => {
        const data = generateTestData(size);

        const bench = new Bench({ time: 500, warmupTime: 100 });

        bench
          .add('JSON.stringify', () => {
            JSON.stringify(data);
          })
          .add('AXON serialize', () => {
            AxonSerializer.serialize(data, 'TestData');
          })
          .add('AXON compiled', () => {
            compiledTestDataCodec.serialize(data);
          })
          .add('AXON v2 CompactLlm', () => {
            AxonSerializer.serializeCompactLlm(data, 'TestData');
          })
          .add('AXON Binary v3', () => {
            AxonBinarySerializer.serializeBinary(data, 'TestData', 'none');
          })
          .add('TOON encode', () => {
            toonEncode(data);
          });

        await bench.run();

        const jsonSize = JSON.stringify(data).length;
        const axonSize = AxonSerializer.serialize(data, 'TestData').length;
        const axonV2Size = AxonSerializer.serializeCompactLlm(data, 'TestData').length;
        const axonBinSize = AxonBinarySerializer.serializeBinary(data, 'TestData', 'none').byteLength;
        const axonBinZstdSize = AxonBinarySerializer.serializeBinary(data, 'TestData', 'zstd').byteLength;
        const toonSize = toonEncode(data).length;

        console.log(`\n=== Serialization Benchmark (${size} records) ===`);
        console.table(
          bench.tasks.map((task) => ({
            'Task Name': task.name,
            'ops/sec': Math.round(task.result!.hz).toLocaleString(),
            'Avg (μs)': (task.result!.mean * 1000).toFixed(2),
            'Min (μs)': (task.result!.min * 1000).toFixed(2),
            Samples: task.result!.samples.length,
          }))
        );

        console.log(`\nOutput Sizes (${size} records):`);
        console.log(`  JSON:            ${jsonSize.toLocaleString()} bytes (100.0%)`);
        console.log(`  TOON:            ${toonSize.toLocaleString()} bytes (${((toonSize / jsonSize) * 100).toFixed(1)}%)`);
        console.log(`  AXON v1:         ${axonSize.toLocaleString()} bytes (${((axonSize / jsonSize) * 100).toFixed(1)}%)`);
        console.log(`  AXON v2 LLM:     ${axonV2Size.toLocaleString()} bytes (${((axonV2Size / jsonSize) * 100).toFixed(1)}%)`);
        console.log(`  AXON Binary v3:  ${axonBinSize.toLocaleString()} bytes (${((axonBinSize / jsonSize) * 100).toFixed(1)}%)`);
        console.log(`  AXON Bin+Zstd:   ${axonBinZstdSize.toLocaleString()} bytes (${((axonBinZstdSize / jsonSize) * 100).toFixed(1)}%)`);

        expect(bench.tasks.length).toBe(6);
      });
    }
  });

  describe('Parsing Performance', () => {
    const testSizes = [100, 1000, 5000];

    for (const size of testSizes) {
      it(`should benchmark parsing with ${size} records`, async () => {
        const data = generateTestData(size);

        const jsonData = JSON.stringify(data);
        const axonData = AxonSerializer.serialize(data, 'TestData');
        const axonV2Data = AxonSerializer.serializeCompactLlm(data, 'TestData');
        const axonBinData = AxonBinarySerializer.serializeBinary(data, 'TestData', 'none');
        const toonData = toonEncode(data);

        const bench = new Bench({ time: 500, warmupTime: 100 });

        bench
          .add('JSON.parse', () => {
            JSON.parse(jsonData);
          })
          .add('AXON deserialize', () => {
            AxonSerializer.deserialize<TestData>(axonData);
          })
          .add('AXON v2 deserialize', () => {
            AxonSerializer.deserialize<TestData>(axonV2Data);
          })
          .add('AXON Binary v3', () => {
            AxonBinarySerializer.deserializeBinary<TestData>(axonBinData);
          })
          .add('TOON decode', () => {
            toonDecode(toonData);
          });

        await bench.run();

        console.log(`\n=== Parsing Benchmark (${size} records) ===`);
        console.table(
          bench.tasks.map((task) => ({
            'Task Name': task.name,
            'ops/sec': Math.round(task.result!.hz).toLocaleString(),
            'Avg (μs)': (task.result!.mean * 1000).toFixed(2),
            'Min (μs)': (task.result!.min * 1000).toFixed(2),
            Samples: task.result!.samples.length,
          }))
        );

        expect(bench.tasks.length).toBe(5);
      });
    }
  });

  describe('Round-trip Performance', () => {
    const testSizes = [100, 1000, 5000];

    for (const size of testSizes) {
      it(`should benchmark full round-trip with ${size} records`, async () => {
        const data = generateTestData(size);

        const bench = new Bench({ time: 500, warmupTime: 100 });

        bench
          .add('JSON round-trip', () => {
            const serialized = JSON.stringify(data);
            JSON.parse(serialized);
          })
          .add('AXON round-trip', () => {
            const serialized = AxonSerializer.serialize(data, 'TestData');
            AxonSerializer.deserialize<TestData>(serialized);
          })
          .add('AXON compiled round-trip', () => {
            const serialized = compiledTestDataCodec.serialize(data);
            compiledTestDataCodec.deserialize(serialized);
          })
          .add('AXON Binary v3 round-trip', () => {
            const bytes = AxonBinarySerializer.serializeBinary(data, 'TestData', 'none');
            AxonBinarySerializer.deserializeBinary<TestData>(bytes);
          })
          .add('TOON round-trip', () => {
            const serialized = toonEncode(data);
            toonDecode(serialized);
          });

        await bench.run();

        console.log(`\n=== Round-trip Benchmark (${size} records) ===`);
        console.table(
          bench.tasks.map((task) => ({
            'Task Name': task.name,
            'ops/sec': Math.round(task.result!.hz).toLocaleString(),
            'Avg (μs)': (task.result!.mean * 1000).toFixed(2),
            'Min (μs)': (task.result!.min * 1000).toFixed(2),
            Samples: task.result!.samples.length,
          }))
        );

        expect(bench.tasks.length).toBe(5);
      });
    }
  });

  describe('Low-level Parser Performance', () => {
    it('should benchmark AxonParser.parse vs callback API', async () => {
      const data = generateSimpleData(10000);
      const axonData = AxonSerializer.serialize(data, 'SimpleData');

      let callbackCount = 0;
      const bench = new Bench({ time: 500, warmupTime: 100 });

      bench
        .add('AxonParser.parse()', () => {
          AxonParser.parse(axonData);
        })
        .add('AxonParser.parseWithCallback()', () => {
          AxonParser.parseWithCallback(axonData, () => {
            callbackCount++;
          });
        });

      await bench.run();

      console.log(`\n=== Parser API Benchmark (10000 records) ===`);
      console.table(
        bench.tasks.map((task) => ({
          'Task Name': task.name,
          'ops/sec': Math.round(task.result!.hz).toLocaleString(),
          'Avg (μs)': (task.result!.mean * 1000).toFixed(2),
          Samples: task.result!.samples.length,
        }))
      );

      expect(callbackCount).toBeGreaterThan(0);
    });

    it('should benchmark field access methods', async () => {
      const row = '123|Alice Smith|alice@example.com|30|1|5432.10|2024-01-15T10:30:00.000Z';

      const bench = new Bench({ time: 200, warmupTime: 50 });

      bench
        .add('countFields()', () => {
          AxonParser.countFields(row);
        })
        .add('getFieldAt()', () => {
          AxonParser.getFieldAt(row, 3);
        });

      await bench.run();

      console.log(`\n=== Field Access Benchmark ===`);
      console.table(
        bench.tasks.map((task) => ({
          'Task Name': task.name,
          'ops/sec': Math.round(task.result!.hz).toLocaleString(),
          'Avg (ns)': (task.result!.mean * 1_000_000).toFixed(1),
          Samples: task.result!.samples.length,
        }))
      );

      expect(bench.tasks.length).toBe(2);
    });
  });

  describe('Memory Efficiency (Output Size)', () => {
    it('should compare output sizes across formats', () => {
      const sizes = [100, 1000, 10000];

      console.log('\n=== Output Size Comparison ===');
      console.log('Records | JSON Size  | TOON Size  | AXON v1    | AXON v2    | Bin v3     | Bin+Zstd');
      console.log('--------|------------|------------|------------|------------|------------|----------');

      for (const size of sizes) {
        const data = generateTestData(size);

        const jsonSize = JSON.stringify(data).length;
        const toonSize = toonEncode(data).length;
        const axonSize = AxonSerializer.serialize(data, 'TestData').length;
        const axonV2Size = AxonSerializer.serializeCompactLlm(data, 'TestData').length;
        const binSize = AxonBinarySerializer.serializeBinary(data, 'TestData', 'none').byteLength;
        const zstdSize = AxonBinarySerializer.serializeBinary(data, 'TestData', 'zstd').byteLength;

        console.log(
          `${String(size).padStart(7)} | ${String(jsonSize).padStart(10)} | ${String(toonSize).padStart(10)} | ${String(axonSize).padStart(10)} | ${String(axonV2Size).padStart(10)} | ${String(binSize).padStart(10)} | ${String(zstdSize).padStart(8)}`
        );

        expect(axonV2Size).toBeLessThan(axonSize);
        expect(axonSize).toBeLessThan(jsonSize);
      }
    });
  });
});
