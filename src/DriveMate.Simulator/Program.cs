using DriveMate.Simulator;

// The standard Modbus port, 502, is left free for real devices.
const int DefaultServoPort = 1502;
const int DefaultRemoteIoPort = 1503;

int servoPort = args.Length > 0 ? int.Parse(args[0]) : DefaultServoPort;
int remoteIoPort = args.Length > 1 ? int.Parse(args[1]) : DefaultRemoteIoPort;

var servo = new SimulatedServo();
var remoteIo = new SimulatedRemoteIo();
await using var servoServer = new SimulatorServer(servo, servoPort);
await using var remoteIoServer = new SimulatorServer(remoteIo, remoteIoPort);

Console.WriteLine("DriveMate simulator: made-up devices that exist only as software. No real hardware is involved.");
Console.WriteLine($"  SD-100 servo drive:     127.0.0.1:{servoServer.Port}, unit ID 1");
Console.WriteLine($"  SR-8 remote I/O module: 127.0.0.1:{remoteIoServer.Port}, unit ID 1");

if (Console.IsInputRedirected)
{
    // Started by a script with no keyboard: run until the process is stopped.
    await Task.Delay(Timeout.Infinite);
}

Console.WriteLine("Keys: 4 = force servo fault F004, 2 = force servo fault F002, 3 = flip I/O Input 3, Q = quit.");
while (true)
{
    switch (Console.ReadKey(intercept: true).Key)
    {
        case ConsoleKey.D4:
            servo.InjectFault(SimulatedServo.FaultOvercurrent);
            Console.WriteLine("Forced fault F004 (overcurrent).");
            break;
        case ConsoleKey.D2:
            servo.InjectFault(SimulatedServo.FaultOverheating);
            Console.WriteLine("Forced fault F002 (overheating).");
            break;
        case ConsoleKey.D3:
            Console.WriteLine($"Input 3 is now {(remoteIo.FlipInput3() ? "on" : "off")}.");
            break;
        case ConsoleKey.Q:
            return;
    }
}
