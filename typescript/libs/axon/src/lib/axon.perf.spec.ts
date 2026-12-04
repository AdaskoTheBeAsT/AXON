import { Bench } from 'tinybench';
import { encode as toonEncode, decode as toonDecode } from '@toon-format/toon';
import { AxonParser, AxonSerializer } from './axon.js';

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
      balance: Math.round(Math.random() * 10000 * 100) / 100,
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
      value: Math.round(Math.random() * 1000 * 100) / 100,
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
          .add('TOON encode', () => {
            toonEncode(data);
          });

        await bench.run();

        // Get output sizes
        const jsonSize = JSON.stringify(data).length;
        const axonSize = AxonSerializer.serialize(data, 'TestData').length;
        const toonSize = toonEncode(data).length;

        console.log(`\n=== Serialization Benchmark (${size} records) ===`);
        console.table(
          bench.tasks.map((task) => ({
            'Task Name': task.name,
            'ops/sec': Math.round(task.result!.hz).toLocaleString(),
            'Avg (ms)': (task.result!.mean * 1000).toFixed(3),
            'Min (ms)': (task.result!.min * 1000).toFixed(3),
            'Max (ms)': (task.result!.max * 1000).toFixed(3),
            Samples: task.result!.samples.length,
          }))
        );

        console.log(`\nOutput Sizes:`);
        console.log(`  JSON: ${jsonSize.toLocaleString()} bytes`);
        console.log(`  AXON: ${axonSize.toLocaleString()} bytes (${((axonSize / jsonSize) * 100).toFixed(1)}% of JSON)`);
        console.log(`  TOON: ${toonSize.toLocaleString()} bytes (${((toonSize / jsonSize) * 100).toFixed(1)}% of JSON)`);

        expect(bench.tasks.length).toBe(3);
      });
    }
  });

  describe('Parsing Performance', () => {
    const testSizes = [100, 1000, 5000];

    for (const size of testSizes) {
      it(`should benchmark parsing with ${size} records`, async () => {
        const data = generateTestData(size);

        // Prepare serialized data
        const jsonData = JSON.stringify(data);
        const axonData = AxonSerializer.serialize(data, 'TestData');
        const toonData = toonEncode(data);

        const bench = new Bench({ time: 500, warmupTime: 100 });

        bench
          .add('JSON.parse', () => {
            JSON.parse(jsonData);
          })
          .add('AXON deserialize', () => {
            AxonSerializer.deserialize<TestData>(axonData);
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
            'Avg (ms)': (task.result!.mean * 1000).toFixed(3),
            'Min (ms)': (task.result!.min * 1000).toFixed(3),
            'Max (ms)': (task.result!.max * 1000).toFixed(3),
            Samples: task.result!.samples.length,
          }))
        );

        expect(bench.tasks.length).toBe(3);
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
            'Avg (ms)': (task.result!.mean * 1000).toFixed(3),
            'Min (ms)': (task.result!.min * 1000).toFixed(3),
            'Max (ms)': (task.result!.max * 1000).toFixed(3),
            Samples: task.result!.samples.length,
          }))
        );

        expect(bench.tasks.length).toBe(3);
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
          'Avg (ms)': (task.result!.mean * 1000).toFixed(3),
          Samples: task.result!.samples.length,
        }))
      );

      // Suppress unused variable warning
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
          'Avg (μs)': (task.result!.mean * 1000000).toFixed(3),
          Samples: task.result!.samples.length,
        }))
      );

      expect(bench.tasks.length).toBe(2);
    });
  });

  describe('Time Series Serialization Performance', () => {
    it('should benchmark time series vs standard serialization', async () => {
      const data = generateTestData(5000);
      const baseDate = new Date('2024-01-01T00:00:00.000Z');

      const bench = new Bench({ time: 500, warmupTime: 100 });

      bench
        .add('Standard AXON', () => {
          AxonSerializer.serialize(data, 'TestData');
        })
        .add('TimeSeries AXON', () => {
          AxonSerializer.serializeTimeSeries(data, 'TestData', baseDate);
        });

      await bench.run();

      const standardSize = AxonSerializer.serialize(data, 'TestData').length;
      const timeSeriesSize = AxonSerializer.serializeTimeSeries(data, 'TestData', baseDate).length;

      console.log(`\n=== Time Series Benchmark (5000 records) ===`);
      console.table(
        bench.tasks.map((task) => ({
          'Task Name': task.name,
          'ops/sec': Math.round(task.result!.hz).toLocaleString(),
          'Avg (ms)': (task.result!.mean * 1000).toFixed(3),
          Samples: task.result!.samples.length,
        }))
      );

      console.log(`\nOutput Sizes:`);
      console.log(`  Standard:   ${standardSize.toLocaleString()} bytes`);
      console.log(`  TimeSeries: ${timeSeriesSize.toLocaleString()} bytes (${((timeSeriesSize / standardSize) * 100).toFixed(1)}% of standard)`);

      expect(bench.tasks.length).toBe(2);
    });
  });

  describe('Memory Efficiency (Output Size)', () => {
    it('should compare output sizes across formats', () => {
      const sizes = [100, 1000, 10000];

      console.log('\n=== Output Size Comparison ===');
      console.log('Records | JSON Size  | AXON Size  | TOON Size  | AXON %  | TOON %');
      console.log('--------|------------|------------|------------|---------|--------');

      for (const size of sizes) {
        const data = generateTestData(size);

        const jsonSize = JSON.stringify(data).length;
        const axonSize = AxonSerializer.serialize(data, 'TestData').length;
        const toonSize = toonEncode(data).length;

        console.log(
          `${String(size).padStart(7)} | ${String(jsonSize).padStart(10)} | ${String(axonSize).padStart(10)} | ${String(toonSize).padStart(10)} | ${((axonSize / jsonSize) * 100).toFixed(1).padStart(6)}% | ${((toonSize / jsonSize) * 100).toFixed(1).padStart(6)}%`
        );

        expect(axonSize).toBeLessThan(jsonSize);
      }
    });
  });

  describe('Special Character Handling Performance', () => {
    it('should benchmark escaping performance', async () => {
      const dataWithSpecialChars: SimpleData[] = [];
      for (let i = 0; i < 1000; i++) {
        dataWithSpecialChars.push({
          id: i,
          name: `User|with\nspecial\tchars"${i}`,
          value: i * 1.5,
        });
      }

      const dataWithoutSpecialChars: SimpleData[] = [];
      for (let i = 0; i < 1000; i++) {
        dataWithoutSpecialChars.push({
          id: i,
          name: `UserWithNormalName${i}`,
          value: i * 1.5,
        });
      }

      const bench = new Bench({ time: 300, warmupTime: 100 });

      bench
        .add('AXON with special chars', () => {
          AxonSerializer.serialize(dataWithSpecialChars, 'Data');
        })
        .add('AXON without special chars', () => {
          AxonSerializer.serialize(dataWithoutSpecialChars, 'Data');
        });

      await bench.run();

      console.log(`\n=== Special Character Escaping Benchmark (1000 records) ===`);
      console.table(
        bench.tasks.map((task) => ({
          'Task Name': task.name,
          'ops/sec': Math.round(task.result!.hz).toLocaleString(),
          'Avg (ms)': (task.result!.mean * 1000).toFixed(3),
          Samples: task.result!.samples.length,
        }))
      );

      expect(bench.tasks.length).toBe(2);
    });
  });

  describe('Format Samples', () => {
    it('should show sample outputs for each format', () => {
      const sampleData = [
        { id: 1, name: 'Alice', email: 'alice@test.com', age: 30, active: true, balance: 1234.56, createdAt: '2024-01-01T00:00:00.000Z' },
        { id: 2, name: 'Bob', email: 'bob@test.com', age: 25, active: false, balance: 789.12, createdAt: '2024-01-02T00:00:00.000Z' },
      ];

      const jsonOutput = JSON.stringify(sampleData, null, 2);
      const axonOutput = AxonSerializer.serialize(sampleData, 'User');
      const toonOutput = toonEncode(sampleData);

      console.log('\n=== Format Samples (2 records) ===');
      console.log('\n--- JSON ---');
      console.log(jsonOutput);
      console.log(`\nSize: ${jsonOutput.length} bytes`);

      console.log('\n--- AXON ---');
      console.log(axonOutput);
      console.log(`Size: ${axonOutput.length} bytes`);

      console.log('\n--- TOON ---');
      console.log(toonOutput);
      console.log(`Size: ${toonOutput.length} bytes`);

      expect(axonOutput.length).toBeLessThan(jsonOutput.length);
    });
  });
});
