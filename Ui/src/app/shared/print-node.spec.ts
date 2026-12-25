import { expect, it, vi } from 'vitest';
import { printNode } from './print-node';

it('prints a copy and puts the cursor back where it was', async () => {
  const input = document.body.appendChild(document.createElement('input'));
  const node = document.createElement('p');
  node.textContent = 'RG00042';
  input.value = '3.2';
  input.addEventListener('focus', () => input.select()); // as the number editor does
  input.focus();
  input.setSelectionRange(3, 3);
  const print = vi.spyOn(window, 'print').mockImplementation(() => {
    expect(document.querySelector('.cf-print-host')?.textContent).toBe('RG00042');
    input.blur(); // what hiding the page for the print can do
    window.dispatchEvent(new Event('afterprint'));
  });
  await printNode(node);
  expect(print).toHaveBeenCalledOnce();
  expect(document.querySelector('.cf-print-host')).toBeNull();
  expect(document.activeElement).toBe(input);
  expect([input.selectionStart, input.selectionEnd]).toEqual([3, 3]); // typing goes on after "3.2"
  input.remove();
});
