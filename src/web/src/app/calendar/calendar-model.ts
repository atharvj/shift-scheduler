import { Shift } from '../types';

export interface CalendarEvent {
  shift: Shift;
  start: number;
  end: number;
  lane: number;
  laneCount: number;
}

export function localWeekStart(date: Date): Date {
  const start = new Date(date);
  start.setHours(0, 0, 0, 0);
  start.setDate(start.getDate() - ((start.getDay() + 6) % 7));
  return start;
}

export function plusDays(date: Date, days: number): Date {
  const result = new Date(date);
  result.setDate(date.getDate() + days);
  return result;
}

export function toLocalInput(value: Date | string): string {
  const date = new Date(value);
  const pad = (part: number) => part.toString().padStart(2, '0');
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(date.getHours())}:${pad(date.getMinutes())}`;
}

export function toInstant(value: string): string | undefined {
  const date = new Date(value);
  return !Number.isNaN(date.valueOf()) && toLocalInput(date) === value ? date.toISOString() : undefined;
}

export function eventsForDay(day: Date, shifts: Shift[]): CalendarEvent[] {
  const nextDay = plusDays(day, 1);
  const time = (date: Date) => date.getHours() * 60 + date.getMinutes();
  const result = shifts.flatMap(shift => {
    const start = new Date(shift.start);
    const end = new Date(shift.end);
    if (start >= nextDay || end <= day) return [];
    const localStart = start <= day ? 0 : time(start);
    const localEnd = end >= nextDay ? 1440 : Math.max(localStart + 1, time(end));
    return [{ shift, start: localStart, end: localEnd, lane: 0, laneCount: 1 }];
  }).sort((first, second) => first.start - second.start || second.end - first.end);

  for (let index = 0; index < result.length;) {
    const groupStart = index;
    const laneEnds: number[] = [];
    let clusterEnd = result[index].end;
    do {
      const event = result[index++];
      const available = laneEnds.findIndex(end => end <= event.start);
      event.lane = available >= 0 ? available : laneEnds.length;
      laneEnds[event.lane] = event.end;
      clusterEnd = Math.max(clusterEnd, event.end);
    } while (index < result.length && result[index].start < clusterEnd);

    for (let position = groupStart; position < index; position++) {
      result[position].laneCount = laneEnds.length;
    }
  }
  return result;
}
