import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createHttp } from './http';

test('401 交回的是那次请求用的令牌，不是答复到达时的令牌', async () => {
  let current: string | null = 'old';
  let answer!: (response: Response) => void;
  const rejected: string[] = [];
  const http = createHttp({
    baseUrl: 'http://localhost',
    getToken: () => current,
    onUnauthorized: (token) => rejected.push(token),
    fetch: () => new Promise<Response>((resolve) => (answer = resolve)),
  });

  const pending = http.fetch('http://localhost/api');
  current = 'new';
  answer(new Response(null, { status: 401 }));
  await pending;

  assert.deepEqual(rejected, ['old']);
});

test('没有带令牌的请求收到 401 时不回调', async () => {
  const rejected: string[] = [];
  const http = createHttp({
    baseUrl: 'http://localhost',
    getToken: () => null,
    onUnauthorized: (token) => rejected.push(token),
    fetch: async () => new Response(null, { status: 401 }),
  });

  await http.fetch('http://localhost/api/auth/login');

  assert.deepEqual(rejected, []);
});
