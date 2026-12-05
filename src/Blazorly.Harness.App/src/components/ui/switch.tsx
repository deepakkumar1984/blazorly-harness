import * as React from 'react';
import * as SwitchPrimitive from '@radix-ui/react-switch';
import { cn } from '@/lib/utils';

export const Switch = React.forwardRef<
  React.ComponentRef<typeof SwitchPrimitive.Root>,
  React.ComponentPropsWithoutRef<typeof SwitchPrimitive.Root>
>(({ className, ...props }, ref) => (
  <SwitchPrimitive.Root
    ref={ref}
    className={cn(
      'peer inline-flex h-5.5 w-10 shrink-0 cursor-pointer items-center rounded-full border-2 outline-none transition-[background-color,border-color] duration-200',
      'data-[state=checked]:border-primary data-[state=checked]:bg-primary',
      'data-[state=unchecked]:border-neutral-200 data-[state=unchecked]:bg-neutral-100',
      'focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring',
      'disabled:cursor-not-allowed disabled:opacity-50',
      className,
    )}
    {...props}
  >
    <SwitchPrimitive.Thumb
      className={cn(
        'pointer-events-none block size-4 rounded-full shadow-xs transition-transform duration-200',
        'data-[state=checked]:translate-x-4.5 data-[state=checked]:bg-primary-foreground',
        'data-[state=unchecked]:translate-x-0.5 data-[state=unchecked]:bg-[#ffffff] dark:data-[state=unchecked]:bg-neutral-500',
      )}
    />
  </SwitchPrimitive.Root>
));
Switch.displayName = SwitchPrimitive.Root.displayName;
