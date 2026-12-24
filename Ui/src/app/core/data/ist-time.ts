/** An instant as Indian time, dd/MM/yyyy HH:mm, whatever the PC's time zone (audit times are shown in IST). */
const IST = new Intl.DateTimeFormat('en-GB', {
  timeZone: 'Asia/Kolkata', day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit', hour12: false,
});
export const istTime = (iso: string): string => IST.format(new Date(iso)).replace(',', '');
