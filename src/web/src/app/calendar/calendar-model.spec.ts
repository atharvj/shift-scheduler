import { describe, expect, it } from 'vitest';
import { eventsForDay, localWeekStart, plusDays, toInstant, toLocalInput } from './calendar-model';
import { Shift } from '../types';

const winterMonday = new Date(2030, 1, 11);
const shift = (id: string, day: number, startHour: number, endDay: number, endHour: number): Shift => ({
  id, name: id, requirements: [{ role: 'check-in', count: 1 }],
  start: new Date(2030, 1, day, startHour).toISOString(),
  end: new Date(2030, 1, endDay, endHour).toISOString(),
});

describe('weekly calendar', () => {
  it('starts the week on Monday even on Sunday', () => {
    expect(localWeekStart(plusDays(winterMonday, 6))).toEqual(winterMonday);
  });

  it('places overlapping events in different lanes and reuses a lane at the boundary', () => {
    const events = eventsForDay(winterMonday, [
      shift('first', 11, 9, 11, 12), shift('second', 11, 10, 11, 11), shift('third', 11, 11, 11, 13),
    ]);
    expect(events.map(event => event.lane)).toEqual([0, 1, 1]);
    expect(events.map(event => event.laneCount)).toEqual([2, 2, 2]);
  });

  it('splits overnight shifts into both days and excludes a shift ending at midnight', () => {
    const overnight = shift('overnight', 10, 22, 11, 2);
    const exactBoundary = shift('ends at midnight', 10, 21, 11, 0);
    const [event] = eventsForDay(winterMonday, [overnight, exactBoundary]);
    expect(eventsForDay(winterMonday, [overnight, exactBoundary])).toHaveLength(1);
    expect([event.start, event.end]).toEqual([0, 120]);
    expect(eventsForDay(plusDays(winterMonday, -1), [overnight])[0].end).toBe(1440);
  });

  it('round-trips whole-minute local input and rejects normalized invalid dates', () => {
    const valid = '2030-02-11T09:00';
    expect(toLocalInput(toInstant(valid)!)).toBe(valid);
    expect(toInstant('2030-02-31T09:00')).toBeUndefined();
  });
});
