import { describe, expect, it } from 'vitest';
import { coversWindow } from './availability-editor';

function slot(start: string, end: string) {
  return { start: `2030-02-11T${start}:00Z`, end: `2030-02-11T${end}:00Z` };
}

describe('availability coverage', () => {
  it('combines adjacent and overlapping time windows', () => {
    expect(coversWindow([slot('09:30', '10:00'), slot('08:00', '09:30'), slot('09:15', '10:15')], slot('09:00', '10:10'))).toBe(true);
  });

  it('leaves a shift open when its windows have a gap', () => {
    expect(coversWindow([slot('09:00', '09:30'), slot('09:31', '10:00')], slot('09:00', '10:00'))).toBe(false);
  });
});
