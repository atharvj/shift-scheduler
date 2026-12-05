import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, expect, it } from 'vitest';
import { Api } from './api';

afterEach(() => TestBed.inject(HttpTestingController).verify());

it('publishes the reviewed job against its exact input revision', async () => {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  const api = TestBed.inject(Api);
  const result = api.publish('org', 'period', 'reviewed-job', 'input-revision');
  const request = TestBed.inject(HttpTestingController).expectOne('/api/organizations/org/periods/period/publish');
  expect(request.request.method).toBe('POST');
  expect(request.request.headers.get('If-Match')).toBe('"input-revision"');
  expect(request.request.body).toEqual({ jobId: 'reviewed-job' });
  request.flush({ id: 'published', jobId: 'reviewed-job' });
  expect((await result).id).toBe('published');
});
