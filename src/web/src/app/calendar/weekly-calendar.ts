import { DatePipe } from '@angular/common';
import { afterNextRender, Component, computed, effect, ElementRef, inject, Injector, input, signal, viewChild } from '@angular/core';
import { Assignment, Shift } from '../types';
import { CalendarEvent, eventsForDay, localWeekStart, plusDays } from './calendar-model';

@Component({
  selector: 'app-weekly-calendar',
  imports: [DatePipe],
  templateUrl: './weekly-calendar.html',
})
export class WeeklyCalendar {
  readonly periodId = input.required<string>();
  readonly shifts = input.required<Shift[]>();
  readonly assignments = input<Assignment[]>([]);
  readonly names = input<Record<string, string>>({});
  readonly personal = input(false);

  readonly view = signal<'calendar' | 'list'>(typeof matchMedia !== 'undefined' && matchMedia('(max-width: 640px)').matches ? 'list' : 'calendar');
  readonly start = signal(localWeekStart(new Date()));
  readonly selected = signal<Shift | null>(null);
  readonly days = computed(() => Array.from({ length: 7 }, (_, i) => {
    const day = plusDays(this.start(), i);
    return { day, events: eventsForDay(day, this.shifts()) };
  }));
  readonly end = computed(() => plusDays(this.start(), 6));
  readonly timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone.replaceAll('_', ' ');
  readonly visibleEvents = computed(() => this.days().flatMap(entry => entry.events));
  readonly firstHour = computed(() => Math.min(8, Math.floor(Math.min(...this.visibleEvents().map(event => event.start)) / 60)));
  readonly lastHour = computed(() => Math.max(18, Math.ceil(Math.max(...this.visibleEvents().map(event => event.end)) / 60)));
  readonly hours = computed(() => Array.from({ length: this.lastHour() - this.firstHour() }, (_, index) => this.firstHour() + index));
  private readonly injector = inject(Injector);
  private readonly detail = viewChild<ElementRef<HTMLElement>>('shiftDetail');
  private trigger?: HTMLElement;
  private previousPeriod = '';
  private hadShifts = false;

  constructor() {
    effect(() => {
      const periodId = this.periodId();
      const shifts = this.shifts();
      if (periodId !== this.previousPeriod || (!this.hadShifts && shifts.length > 0)) {
        const firstShift = [...shifts].sort((a, b) => Date.parse(a.start) - Date.parse(b.start))[0];
        this.start.set(localWeekStart(firstShift ? new Date(firstShift.start) : new Date()));
        this.selected.set(null);
      }
      this.previousPeriod = periodId;
      this.hadShifts = shifts.length > 0;
    });
  }

  shiftWeek(weeks: number) { this.start.update(start => plusDays(start, weeks * 7)); this.selected.set(null); }
  currentWeek() { this.start.set(localWeekStart(new Date())); this.selected.set(null); }
  open(shift: Shift, event: MouseEvent) {
    this.trigger = event.currentTarget as HTMLElement;
    this.selected.set(shift);
    afterNextRender(() => this.detail()?.nativeElement.focus(), { injector: this.injector });
  }
  close() {
    this.selected.set(null);
    this.trigger?.focus();
  }
  assigned(shiftId: string) { return this.assignments().filter(row => row.shiftId === shiftId); }
  required(shift: Shift) { return shift.requirements.reduce((total, row) => total + row.count, 0); }
  tone(shift: Shift) {
    const role = shift.requirements[0]?.role ?? '';
    return role === 'lead' ? 'lavender' : role === 'check-in' ? 'blue' : role === 'sort' ? 'mint' : 'sand';
  }
  hourLabel(hour: number) {
    return `${hour % 12 || 12} ${hour < 12 ? 'AM' : 'PM'}`;
  }
  eventTop(event: CalendarEvent) {
    return (event.start - this.firstHour() * 60) / 60 * 48;
  }
  eventHeight(event: CalendarEvent) { return Math.max(19, (event.end - event.start) / 60 * 48 - 2); }
}
